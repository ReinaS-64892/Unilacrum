// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.AssetBundle;
using Unilacrum.Yaml;
using Unilacrum.Prefabs;

var sceneLimit = ScenePackage.DefaultSceneLimit;
if (args is ["model-to-scene" or "scene-to-yaml" or "scene-to-bundle", _, _, .., "--large-scene"])
{
    sceneLimit = ScenePackage.LargeSceneLimit;
    args = args[..^1];
}
var sceneImport = args is ["yaml-to-scene", _, _, ..] &&
    args.Skip(3).All(a => a is "--allow-loss" or "--preserve-guid") &&
    args.Skip(3).Distinct().Count() == args.Length - 3;
var bundleExport = args is ["scene-to-bundle", _, _, "Linux64" or "Win64" or "Android" or "iOS"] or
    ["scene-to-bundle", _, _, "Linux64" or "Win64" or "Android" or "iOS", "none" or "lz4" or "lzma" or "lzma7zip"];
var modelImport = args is ["model-to-scene", _, _] or ["model-to-scene", _, _, "--backend", _];
var avatarImport = args is ["avatar-geometry", _, _, _, ..] &&
    args.Skip(4).All(a => a is "--humanoid" or "--playback" or "--liltoon") &&
    args.Skip(4).Distinct().Count() == args.Length - 4;
if (!sceneImport && !bundleExport && !modelImport && !avatarImport && args is not (["flatten-prefab", _, _, _] or ["fbx-ids", _] or ["fbx-to-scene", _, _] or ["scene-to-yaml", _, _] or ["scene-to-yaml", _, _, "--omit-settings"] or
    ["yaml-to-pb", _, _] or ["yaml-to-pb", _, _, "--structured"] or ["pb-to-yaml", _, _]))
{
    Console.Error.WriteLine("Usage: unilacrum-cli avatar-geometry ASSETS INPUT.prefab OUTPUT.ulac [--humanoid] [--playback] [--liltoon]");
    Console.Error.WriteLine("       unilacrum-cli flatten-prefab PROJECT Assets/INPUT.prefab OUTPUT.prefab");
    Console.Error.WriteLine("       unilacrum-cli fbx-ids INPUT.fbx");
    Console.Error.WriteLine("       unilacrum-cli model-to-scene INPUT OUTPUT.ulac [--backend assimp|ufbx] [--large-scene]");
    Console.Error.WriteLine("       unilacrum-cli fbx-to-scene INPUT.fbx OUTPUT.ulac");
    Console.Error.WriteLine("       unilacrum-cli yaml-to-pb INPUT OUTPUT [--structured]");
    Console.Error.WriteLine("       unilacrum-cli pb-to-yaml INPUT OUTPUT");
    Console.Error.WriteLine("       unilacrum-cli scene-to-yaml INPUT.ulac OUTPUT.prefab|OUTPUT.unity [--omit-settings] [--large-scene]");
    Console.Error.WriteLine("       unilacrum-cli yaml-to-scene INPUT.prefab|INPUT.unity OUTPUT.ulac [--allow-loss] [--preserve-guid]");
    Console.Error.WriteLine("       unilacrum-cli scene-to-bundle INPUT.ulac OUTPUT Linux64|Win64|Android|iOS [none|lz4|lzma|lzma7zip] [--large-scene]");
    return 2;
}

try
{
    if (avatarImport)
    {
        string? notices = null;
        void Compile(string directory, int count)
        {
            var script = Path.GetFullPath("checks/LocalAvatar/LilToon/compile.sh");
            if (!File.Exists(script)) throw new FileNotFoundException("Run --liltoon from the Unilacrum checkout.");
            var info = new System.Diagnostics.ProcessStartInfo("bash") { UseShellExecute = false };
            info.ArgumentList.Add(script);
            info.ArgumentList.Add(directory);
            info.ArgumentList.Add(count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Console.WriteLine($"Compiling {count} lilToon D3D11 variant pairs");
            using var process = System.Diagnostics.Process.Start(info) ?? throw new IOException("Cannot start compiler.");
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidDataException("lilToon compilation failed.");
            notices = File.ReadAllText(Path.Combine(directory, "licenses.txt"));
        }
        var avatar = AvatarPrefab.Import(args[1], args[2], includePlayback: args.Skip(4).Contains("--playback"),
            compileLilToon: args.Skip(4).Contains("--liltoon") ? Compile : null);
        if (args.Skip(4).Contains("--humanoid"))
            avatar.Scene.Roots.Single().AddSnapshot(HumanoidRigBuilder.Build(avatar.Scene));
        using var package = new MemoryStream();
        ScenePackage.Write(package, avatar.Scene, ScenePackage.AvatarSceneLimit);
        if (notices != null)
        {
            if (File.Exists(args[3])) throw new IOException("Output already exists.");
            using var license = new StreamWriter(File.Open(args[3] + ".licenses.txt", FileMode.CreateNew, FileAccess.Write));
            license.Write(notices);
        }
        using var stream = File.Open(args[3], FileMode.CreateNew, FileAccess.Write);
        package.WriteTo(stream);
        Console.WriteLine($"Meshes={avatar.Scene.Meshes.Count} Materials={avatar.Scene.Materials.Count} " +
            $"Textures={avatar.Scene.Textures.Count} OmittedScripts={avatar.OmittedScripts}");
        return 0;
    }
    if (args[0] == "flatten-prefab")
    {
        if (!args[3].EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Expected .prefab output.");
        var flat = new PrefabResolver(args[1]).Flatten(args[2]);
        using var stream = File.Open(args[3], FileMode.CreateNew, FileAccess.Write);
        stream.Write(System.Text.Encoding.UTF8.GetBytes(flat.Source));
        return 0;
    }
    if (args[0] == "fbx-ids")
    {
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(FbxModel.Read(args[1]).Objects));
        return 0;
    }
    if (modelImport)
    {
        SceneCommands.ImportModel(args[1], args[2], args.Length == 5 ? args[4] : null, sceneLimit);
        return 0;
    }
    if (args[0] == "fbx-to-scene") { SceneCommands.ImportFbx(args[1], args[2]); return 0; }
    if (args[0] == "scene-to-yaml") { SceneCommands.Export(args[1], args[2], args.Length == 4, sceneLimit); return 0; }
    if (bundleExport)
    {
        var target = args[3] switch
        {
            "Linux64" => BundleTarget.StandaloneLinux64,
            "Win64" => BundleTarget.StandaloneWindows64,
            "Android" => BundleTarget.Android,
            "iOS" => BundleTarget.iOS,
            _ => throw new ArgumentException("Unknown bundle target.")
        };
        var compression = args.ElementAtOrDefault(4) switch
        {
            "lz4" => BundleCompression.Lz4,
            "lzma" => BundleCompression.Lzma,
            "lzma7zip" => BundleCompression.Lzma7Zip,
            _ => BundleCompression.None
        };
        SceneCommands.ExportBundle(args[1], args[2], target, compression, sceneLimit);
        return 0;
    }
    if (sceneImport)
    {
        var options = args.Skip(3);
        SceneCommands.Import(args[1], args[2], options.Contains("--allow-loss"), options.Contains("--preserve-guid"));
        return 0;
    }
    bool encode = args[0] == "yaml-to-pb";
    var yamlPath = encode ? args[1] : args[2];
    var protobufPath = encode ? args[2] : args[1];
    if (!UnityProject.IsYamlPath(yamlPath) || !protobufPath.EndsWith(".pb", StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException("Expected a supported YAML path and a .pb path.");
    using var input = File.OpenRead(args[1]);
    using var buffer = new MemoryStream();
    if (encode) YamlProtobuf.Encode(input, buffer, includeSource: args.Length == 3);
    else YamlProtobuf.Decode(input, buffer);
    using var output = File.Open(args[2], FileMode.CreateNew, FileAccess.Write);
    buffer.WriteTo(output);
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
    or System.ComponentModel.Win32Exception or TimeoutException
    or FormatException or OverflowException or ArgumentException or InvalidOperationException or Assimp.AssimpException or NotSupportedException or YamlDotNet.Core.YamlException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
