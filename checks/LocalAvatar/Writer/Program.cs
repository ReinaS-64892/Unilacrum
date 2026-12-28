// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using System.Text.Json;
using Unilacrum;
using Unilacrum.AssetBundle;

string shaderPackage = args is ["--geometry" or "--humanoid", _, _, _, _] ? args[1] : null;
bool humanoid = shaderPackage != null && args[0] == "--humanoid";
if (shaderPackage != null) args = args[2..];
bool captured = args is ["--captured", _, _, _];
bool standalone = args is ["--compiled", _, _, _];
if (captured || standalone) args = args[1..];
if (args is not [var input, var metadata, var destination] ||
    input != "--pack-diffuse" && !input.EndsWith(".ulac", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Expected [--captured | --compiled | --geometry AvatarShader.ulac | --humanoid AvatarShader.ulac] scene.ulac profile.json output.vrca");
    Console.Error.WriteLine("      or --pack-diffuse DIRECTORY OUTPUT.ulac");
    return 2;
}

try
{
    if (input == "--pack-diffuse") PackDiffuse(metadata, destination);
    else WriteAvatar(input, metadata, destination, captured, shaderPackage, humanoid, standalone);
    return 0;
}
catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or InvalidOperationException
    or NotSupportedException or KeyNotFoundException or JsonException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("Cannot write avatar: " + e.Message);
    return 1;
}

static void PackDiffuse(string directory, string destination)
{
    SnapshotField Stage(string name, int textures)
    {
        var source = File.ReadAllBytes(Path.Combine(directory, name.ToLowerInvariant() + ".dxbc"));
        if (!source.AsSpan().StartsWith("DXBC"u8))
            throw new InvalidDataException("Expected a compiled D3D11 program.");
        // Resource counts for this fixed profile, checked in CompileDiffuse.c.
        // The remaining slots are unused. The D3D compiler owns the whole DXBC payload.
        var program = new byte[38 + source.Length];
        program[0] = 2;
        program[1] = (byte)textures;
        program[2] = 1; // $Globals
        program[3] = (byte)textures; // One sampler per texture
        source.CopyTo(program, 38);
        return SnapshotField.Scalar(name, "D3D11", program);
    }
    var scene = new SceneDocument();
    scene.AddNode("shader", "AvatarDiffuse").AddSnapshot(new ObjectSnapshot("Unilacrum/AvatarDiffuse",
        "Shader", [Stage("Vertex", 0), Stage("Fragment", 1)]));
    using var output = File.Open(destination, FileMode.CreateNew, FileAccess.Write);
    ScenePackage.Write(output, scene);
}

static void WriteAvatar(string input, string metadata, string destination, bool captured, string shaderPackage, bool humanoid, bool standalone)
{
    using var file = File.OpenRead(input);
    var scene = ScenePackage.Read(file, standalone ? ScenePackage.ExtendedAvatarSceneLimit : ScenePackage.AvatarSceneLimit);
    var root = scene.Roots.Single();
    bool compiled = root.Snapshots.Keys.Any(k => k.StartsWith("AvatarMaterial.", StringComparison.Ordinal));
    if (standalone)
    {
        if (!compiled || root.HumanoidAvatar == null || !root.Snapshots.ContainsKey("Animator.avatar") ||
            !root.Snapshots.ContainsKey("AvatarDescriptor") || root.Snapshots.ContainsKey("PipelineManager"))
            throw new InvalidDataException("Expected standalone Humanoid output with compiled shaders.");
        var shaders = root.Snapshots.Values.Where(s => s.Key.StartsWith("AvatarShader.", StringComparison.Ordinal)).ToArray();
        Console.WriteLine($"Shaders={shaders.Length} Passes={shaders.Sum(s => s["passes"].Children.Count)} " +
            $"TextureBindings={scene.Materials.Values.Sum(m => m.Textures.Count)}");
    }
    else if (shaderPackage != null)
    {
        if (compiled || root.Snapshots.ContainsKey("Animator.avatar") != humanoid ||
            (humanoid && root.HumanoidAvatar == null) ||
            !root.Snapshots.ContainsKey("AvatarDescriptor"))
            throw new InvalidDataException("Expected avatar-geometry output with a descriptor and matching --humanoid option.");
        using var shader = File.OpenRead(shaderPackage);
        root.AddSnapshot(ScenePackage.Read(shader).Roots.Single().Snapshots["Unilacrum/AvatarDiffuse"]);
        // Only the in-memory preview loses the rig. Keep all skin bones and bind poses.
        if (!humanoid)
        {
            root.HumanoidAvatar = null;
            root.GenericAvatar = null;
        }
    }
    else if (!captured && (root.GenericAvatar == null || !root.Snapshots.ContainsKey("Animator.avatar") ||
        !root.Snapshots.ContainsKey("Unilacrum/Beacon")))
        throw new InvalidDataException("The Beacon rig or shader is missing. Run checks/LocalAvatar/prepare-beacon.sh first.");
    if (captured && (root.HumanoidAvatar == null && root.GenericAvatar == null ||
        !root.Snapshots.ContainsKey("Animator.avatar") || !compiled && !root.Snapshots.ContainsKey("Unilacrum/AvatarDiffuse")))
        throw new InvalidDataException("Capture the avatar with ULAC_SHADER_PROFILE or AvatarShader.ulac first.");
    if (!scene.Nodes.Any(n => n.MeshId.Length > 0)) throw new InvalidDataException("No meshes.");

    using var json = JsonDocument.Parse(File.ReadAllText(metadata));
    var settings = json.RootElement;
    AvatarProfile.Script Script(string name) =>
        settings.GetProperty(name).GetString()?.Split('|') is [var assembly, var ns, var type]
            ? new(assembly, ns, type) : throw new InvalidDataException(name);
    Vector3 ViewPosition()
    {
        if (shaderPackage != null || captured || standalone)
        {
            var view = root.Snapshots["AvatarDescriptor"]["ViewPosition"];
            if (captured)
            {
                var pipeline = root.Snapshots["PipelineManager"];
                var expected = Script("pipeline");
                if (pipeline.TypeName != expected.Name || pipeline.TypeNamespace != expected.Namespace ||
                    pipeline.AssemblyName != expected.Assembly)
                    throw new InvalidDataException("The captured pipeline does not match this Local Test profile.");
            }
            return new Vector3(view["x"].GetValue<float>(), view["y"].GetValue<float>(), view["z"].GetValue<float>());
        }
        var point = settings.GetProperty("view");
        return new Vector3(point.GetProperty("x").GetSingle(), point.GetProperty("y").GetSingle(), point.GetProperty("z").GetSingle());
    }
    var profile = new AvatarProfile(Script("descriptor"), Script("pipeline"), ViewPosition(), Script("testMarker"));

    // The SDK names the prefab after the captured pipeline. Beacon and
    // older captures without an ID still need a unique local container.
    string id = root.Snapshots.TryGetValue("PipelineManager", out var manager)
        ? manager.Fields.SingleOrDefault(f => f.Name == "blueprintId")?.GetValue<string>() : null;
    if (string.IsNullOrEmpty(id)) id = $"avtr_{Guid.NewGuid():D}";
    root.Name = $"prefab-id-v1_{id}_{Random.Shared.NextInt64(10_000_000_000L):D10}";
    var compression = Environment.GetEnvironmentVariable("ULAC_LOCAL_LZMA") switch
    {
        null or "" or "fast" => BundleCompression.LzmaFast,
        "compact" => BundleCompression.LzmaParallel,
        "classic" => BundleCompression.LzmaAuto,
        _ => throw new ArgumentException("ULAC_LOCAL_LZMA must be fast, compact or classic.")
    };
    using var buffer = new MemoryStream();
    PrefabBundleWriter.Write(buffer, scene, root.Name + ".prefab.unity3d",
        BundleTarget.StandaloneWindows64, compression, profile);
    if (standalone) File.Copy(input + ".licenses.txt", destination + ".licenses.txt");
    using var result = File.Open(destination, FileMode.CreateNew, FileAccess.Write);
    buffer.WriteTo(result);
    var components = scene.Nodes.SelectMany(n => n.Snapshots.Values)
        .Where(s => s.Key.StartsWith("AvatarComponent.", StringComparison.Ordinal)).GroupBy(s => s.TypeName);
    foreach (var group in components.OrderBy(g => g.Key, StringComparer.Ordinal))
        Console.WriteLine($"{group.Key}={group.Count()}");
    var assets = root.Snapshots.Values;
    if (captured)
    {
        var anchors = assets.Where(a => a.Key.StartsWith("AvatarConstraintSource.", StringComparison.Ordinal))
            .Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        int fixedSources = components.Where(g => g.Key == "ParentConstraint").SelectMany(g => g)
            .SelectMany(c => c["m_Sources"].Children)
            .Count(s => anchors.Contains(s["sourceTransform"].GetValue<string>()));
        int shadows = assets.Where(a => a.Key.StartsWith("AvatarShader.", StringComparison.Ordinal))
            .SelectMany(a => a["passes"].Children)
            .Count(pass => pass["m_State"]["m_Tags"]["tags"].Children.Any(t =>
                t["first"].GetValue<string>().Equals("LightMode", StringComparison.OrdinalIgnoreCase) &&
                t["second"].GetValue<string>().Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)));
        Console.WriteLine($"ExternalTransforms={anchors.Count} ExternalParentSources={fixedSources} " +
            $"RenderTextures={assets.Count(a => a.TypeName == "RenderTexture")} ShadowCasters={shadows}");
    }
    var layers = assets.Where(a => a.TypeName == "AnimatorController")
        .SelectMany(a => a["layers"].Children).ToArray();
    var clips = assets.Where(a => a.TypeName == "AnimationClip").ToArray();
    if (root.Snapshots.ContainsKey("AvatarPlayback"))
    {
        var swaps = clips.SelectMany(c => c.Fields.Where(f => f.Name == "materialCurves"))
            .SelectMany(f => f.Children).ToArray();
        Console.WriteLine($"Controllers={assets.Count(a => a.TypeName == "AnimatorController")} " +
            $"Layers={layers.Length} States={layers.Sum(l => l["states"].Children.Count)} " +
            $"Clips={clips.Length} Curves={clips.Sum(c => c["curves"].Children.Count)} " +
            $"MaterialCurves={swaps.Length} MaterialKeys={swaps.Sum(c => c["frames"].Children.Count)} " +
            $"Masks={assets.Count(a => a.TypeName == "AvatarMask")} " +
            $"Behaviours={assets.Count(a => a.Key.StartsWith("AvatarBehaviour.", StringComparison.Ordinal))} " +
            $"Menus={assets.Count(a => a.TypeName == "VRCExpressionsMenu")}");
    }
    Console.WriteLine($"AudioClips={assets.Count(a => a.TypeName == "AudioClip")}");
    Console.WriteLine($"Humanoid={root.HumanoidAvatar != null} Nodes={scene.Nodes.Count} Meshes={scene.Meshes.Count} " +
        $"Materials={scene.Materials.Count} Textures={scene.Textures.Count} Bytes={result.Length}");
}
