using System.Numerics;
using System.Text.Json;
using Unilacrum;
using Unilacrum.AssetBundle;

if (args is not [var input, var metadata, var destination] || !input.EndsWith(".ulac", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Expected BeaconRig.ulac profile.json output.vrca");
    return 2;
}

try
{
    WriteBeacon(input, metadata, destination);
    return 0;
}
catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or InvalidOperationException
    or NotSupportedException or KeyNotFoundException or JsonException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("Cannot write Beacon: " + e.Message);
    return 1;
}

static void WriteBeacon(string input, string metadata, string destination)
{
    using var file = File.OpenRead(input);
    var scene = ScenePackage.Read(file, ScenePackage.LargeSceneLimit);
    var root = scene.Roots.Single();
    if (root.GenericAvatar == null || !root.Snapshots.ContainsKey("Animator.avatar") ||
        !root.Snapshots.ContainsKey("Unilacrum/Beacon"))
        throw new InvalidDataException("The Beacon rig or shader is missing. Run checks/LocalAvatar/prepare-beacon.sh first.");
    if (!scene.Nodes.Any(n => n.MeshId.Length > 0)) throw new InvalidDataException("No meshes.");

    using var json = JsonDocument.Parse(File.ReadAllText(metadata));
    var settings = json.RootElement;
    var view = settings.GetProperty("view");
    AvatarProfile.Script Script(string name) =>
        settings.GetProperty(name).GetString()?.Split('|') is [var assembly, var ns, var type]
            ? new(assembly, ns, type) : throw new InvalidDataException(name);
    var profile = new AvatarProfile(Script("descriptor"), Script("pipeline"),
        new Vector3(view.GetProperty("x").GetSingle(), view.GetProperty("y").GetSingle(), view.GetProperty("z").GetSingle()),
        Script("testMarker"));

    // Each local build has its own container name. No published avatar ID is reused.
    root.Name = $"prefab-id-v1_avtr_{Guid.NewGuid():D}_{Random.Shared.NextInt64(10_000_000_000L):D10}";
    using var buffer = new MemoryStream();
    PrefabBundleWriter.Write(buffer, scene, root.Name + ".prefab.unity3d",
        BundleTarget.StandaloneWindows64, BundleCompression.Lz4HC, profile);
    using var result = File.Open(destination, FileMode.CreateNew, FileAccess.Write);
    buffer.WriteTo(result);
    Console.WriteLine($"Nodes={scene.Nodes.Count} Meshes={scene.Meshes.Count} Materials={scene.Materials.Count} Bytes={result.Length}");
}
