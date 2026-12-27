// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Unilacrum;
using Unilacrum.AssetBundle;
using Unilacrum.Prefabs;
using Unilacrum.Yaml;

static class SceneCommands
{
    internal static void ImportFbx(string input, string output)
    {
        if (!Path.GetExtension(input).Equals(".fbx", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .fbx input.");
        ImportModel(input, output, "assimp");
    }

    internal static void ImportModel(string input, string output, string? backend, int sceneLimit = ScenePackage.DefaultSceneLimit)
    {
        if (!string.Equals(Path.GetExtension(output), ".ulac", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .ulac output.");
        WritePackage(output, new ModelImporter().Import(input, backend), sceneLimit);
    }

    internal static void ExportBundle(string input, string output, BundleTarget target, BundleCompression compression, int sceneLimit)
    {
        if (!string.Equals(Path.GetExtension(input), ".ulac", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .ulac input.");
        using var stream = File.OpenRead(input);
        using var buffer = new MemoryStream();
        var bundleName = Path.GetFileNameWithoutExtension(output).ToLowerInvariant();
        PrefabBundleWriter.Write(buffer, ScenePackage.Read(stream, sceneLimit), bundleName, target, compression);
        using var file = File.Open(output, FileMode.CreateNew, FileAccess.Write);
        buffer.WriteTo(file);
    }

    internal static void Export(string input, string output, bool omitSettings, int sceneLimit)
    {
        if (!input.EndsWith(".ulac", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .ulac input.");
        using var stream = File.OpenRead(input);
        var assets = SceneYaml.Export(ScenePackage.Read(stream, sceneLimit), Path.GetFileName(output), omitSettings);
        string directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var files = new Dictionary<string, string>();
        foreach (var asset in assets.Reverse())
        {
            var path = Path.Combine(directory, asset.Path);
            files.Add(path + ".meta", asset.Metadata!.Source);
            files.Add(path, asset.Content!.Source);
        }
        foreach (var path in files.Keys)
            if (Path.Exists(path)) throw new IOException($"Refusing to overwrite {path}.");
        var created = new List<string>();
        try
        {
            foreach (var (path, text) in files)
            {
                using var file = File.Open(path, FileMode.CreateNew, FileAccess.Write);
                created.Add(path);
                file.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        catch
        {
            foreach (var path in created) File.Delete(path);
            throw;
        }
    }

    internal static void Import(string input, string output, bool allowLoss, bool preserveGuid)
    {
        if (Path.GetExtension(input).ToLowerInvariant() is not (".prefab" or ".unity") ||
            !output.EndsWith(".ulac", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .prefab or .unity input and a .ulac output.");
        var path = Path.GetFullPath(input);
        using var stream = File.OpenRead(path);
        var file = UnityYamlFile.Read(stream);
        var parent = new FileInfo(path).Directory!;
        ReferenceIndex? index = null;
        if (file.Documents.Any(d => d.ClassId == 33))
        {
            var assets = parent;
            while (assets != null && assets.Name != "Assets") assets = assets.Parent;
            if (assets?.Parent != null) index = UnityProject.Scan(assets.Parent.FullName);
            else index = UnityProject.ScanDirectory(parent.FullName);
        }
        var result = SceneYaml.Import(file, index, allowLoss);
        if (preserveGuid)
        {
            using var meta = File.OpenRead(path + ".meta");
            result.Document.AssetGuid = new UnityAsset(input, null, UnityYamlFile.Read(meta)).Guid!;
        }
        if (result.LinkedRenderers.Count > 0)
            Console.Error.WriteLine($"Rendering nodes with retained references: {result.LinkedRenderers.Count}. Supply the referenced assets in the destination project.");
        foreach (string warning in result.Diagnostics) Console.Error.WriteLine(warning);
        WritePackage(output, result.Document);
    }

    private static void WritePackage(string output, SceneDocument scene, int sceneLimit = ScenePackage.DefaultSceneLimit)
    {
        using var data = new MemoryStream();
        ScenePackage.Write(data, scene, sceneLimit);
        using var dest = File.Open(output, FileMode.CreateNew, FileAccess.Write);
        data.WriteTo(dest);
    }
}
