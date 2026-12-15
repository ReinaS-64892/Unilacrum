// Optional Editor-only helper for a trusted project. Select the authorized plugins
// and scripts in the Project window. The output contains private type names and IDs.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class UnilacrumScriptBindings
{
    [Serializable] public sealed class Entry
    {
        public string Guid, Assembly, Name;
        public long FileId;
    }

    [Serializable] public sealed class Result { public List<Entry> Bindings = new List<Entry>(); }

    [MenuItem("Tools/Unilacrum/Export selected script bindings")]
    public static void Export()
    {
        var path = EditorUtility.SaveFilePanel("Private script bindings", "", "bindings", "json");
        if (string.IsNullOrEmpty(path)) return;
        var paths = new List<string>();
        foreach (var guid in Selection.assetGUIDs) paths.Add(AssetDatabase.GUIDToAssetPath(guid));
        Write(paths, path);
    }

    public static void Write(IEnumerable<string> paths, string output)
    {
        var result = new Result();
        foreach (var path in paths)
        {
            if ((!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".cs")) ||
                (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                    (Path.GetFileName(path).StartsWith("Unity", StringComparison.OrdinalIgnoreCase) ||
                     Path.GetFileName(path).StartsWith("Microsoft.Unity", StringComparison.OrdinalIgnoreCase))) ||
                path.StartsWith("Packages/com.unity.", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (!(asset is MonoScript script)) continue;
                var type = script.GetClass();
                if (type == null || type.IsAbstract || !type.IsSubclassOf(typeof(MonoBehaviour))) continue;
                if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out string guid, out long fileId)) continue;
                result.Bindings.Add(new Entry { Guid = guid, FileId = fileId,
                    Assembly = type.Assembly.GetName().Name, Name = type.FullName });
            }
        }
        File.WriteAllText(output, JsonUtility.ToJson(result, true));
    }
}
