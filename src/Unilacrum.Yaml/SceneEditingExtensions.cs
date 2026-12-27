// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Unilacrum.Yaml
{
    public static class SceneEditingExtensions
    {
        public static SceneComponent AddScript(this SceneNode node, string scriptPath,
            params (string Key, ComponentValue Value)[] fields)
        {
            if (!scriptPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Expected a .cs asset.");
            using var meta = File.OpenRead(scriptPath + ".meta");
            var asset = new UnityAsset(scriptPath, null, UnityYamlFile.Read(meta));
            return node.AddMonoBehaviour(asset.Guid ?? throw new InvalidDataException("Missing script GUID."), fields);
        }

        // Unity creates the .meta on import. Never overwrite an existing asset.
        public static void SavePrefab(this SceneDocument scene, string path)
        {
            if (!path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Expected a .prefab path.");
            var assets = SceneYaml.Export(scene, Path.GetFileName(path));
            if (assets.Count != 1)
                throw new InvalidOperationException("Use SceneYaml.Export to save generated dependencies.");
            var bytes = Encoding.UTF8.GetBytes(assets.Single().Content!.Source);
            using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write);
            output.Write(bytes, 0, bytes.Length);
        }
    }
}
