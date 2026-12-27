// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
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
        var lamp = (PluginLamp)components[0];
        var source = (SourceLamp)components[2];
        lamp.options = new List<Tuning> { new Tuning { mode = Mode.Small, scale = 0.5f } };
        lamp.target = root.transform;
        source.samples = new[] { new Tuning { mode = Mode.Large, scale = 2 } };
        source.other = lamp;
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
        UnilacrumScriptBindings.Write(UnilacrumScriptBindings.SdkPaths(), "bindings.json");
        UnilacrumScriptBindings.Write(new[] { "Assets/Lamps/SourceLamp.cs" }, "source-bindings.json");
    }

    public static void Verify()
    {
        var root = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Edited.prefab");
        var lamp = root.GetComponent<PluginLamp>();
        var source = root.GetComponent<SourceLamp>();
        using var pluginData = new SerializedObject(lamp);
        using var sourceData = new SerializedObject(source);
        if (lamp.target != root.transform || lamp.offset != new Vector3(3, -1, 0.125f) || source.other != lamp || source.samples[0].mode != Mode.Large ||
            source.numbers.Length != 2 || source.numbers[0] != int.MinValue || source.numbers[1] != 17 ||
            source.octets.Length != 2 || source.octets[0] != 255 || source.octets[1] != 13 ||
            lamp.options[0].scale != 0.75f || pluginData.FindProperty("powerSecret").floatValue != 12.5f ||
            sourceData.FindProperty("labelSecret").stringValue != "編集: #2")
            throw new System.InvalidOperationException("Edited script values or references changed.");
        File.WriteAllText("verified.txt", "passed");
    }
}
