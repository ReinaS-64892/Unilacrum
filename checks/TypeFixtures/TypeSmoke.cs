using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Demo;

public static class TypeSmoke
{
    public static void Create()
    {
        var root = new GameObject("Fixture");
        var components = new MonoBehaviour[] {
            root.AddComponent<PluginLamp>(), root.AddComponent<OtherLamp>(), root.AddComponent<SourceLamp>()
        };
        var fields = new List<string>();
        foreach (var component in components)
        {
            using var serialized = new SerializedObject(component);
            var it = serialized.GetIterator();
            bool first = true;
            while (it.Next(first))
            {
                first = false;
                if (!it.name.StartsWith("m_")) fields.Add(component.GetType().FullName + "." + it.name);
            }
        }
        PrefabUtility.SaveAsPrefabAsset(root, "Assets/Fixture.prefab");
        File.WriteAllLines("fields.txt", fields);
        UnilacrumScriptBindings.Write(new[] { "Assets/DemoPlugin.dll", "Assets/Lamps/SourceLamp.cs" }, "bindings.json");
    }
}
