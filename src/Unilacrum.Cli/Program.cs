using Unilacrum.Yaml;

if (args is not (["scene-to-yaml", _, _] or ["yaml-to-scene", _, _] or ["yaml-to-scene", _, _, "--allow-loss"] or
    ["yaml-to-pb", _, _] or ["yaml-to-pb", _, _, "--structured"] or ["pb-to-yaml", _, _]))
{
    Console.Error.WriteLine("Usage: unilacrum-cli yaml-to-pb INPUT OUTPUT [--structured]");
    Console.Error.WriteLine("       unilacrum-cli pb-to-yaml INPUT OUTPUT");
    Console.Error.WriteLine("       unilacrum-cli scene-to-yaml INPUT.ulac OUTPUT.prefab|OUTPUT.unity");
    Console.Error.WriteLine("       unilacrum-cli yaml-to-scene INPUT.prefab|INPUT.unity OUTPUT.ulac [--allow-loss]");
    return 2;
}

try
{
    if (args[0] == "scene-to-yaml") { SceneCommands.Export(args[1], args[2]); return 0; }
    if (args[0] == "yaml-to-scene") { SceneCommands.Import(args[1], args[2], args.Length == 4); return 0; }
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
    or ArgumentException or NotSupportedException or YamlDotNet.Core.YamlException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
