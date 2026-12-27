// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

// Compare the generated avatar's attached scripts and expression assets. Record values in memory
// before each bundle is unloaded. Report differing property paths, never IDs.
internal sealed class ScriptFields
{
    readonly Dictionary<string, object> values = new();
    public int Count => values.Count;

    public ScriptFields(GameObject avatar)
    {
        var root = avatar.transform;
        var assets = new Dictionary<Object, int>();
        var pending = new Queue<Object>(avatar.GetComponentsInChildren<MonoBehaviour>(true).Where(c => c));

        string Reference(Object target)
        {
            if (!target) return "<null>";
            var gameObject = target as GameObject;
            var component = target as Component;
            if (component) gameObject = component.gameObject;
            if (gameObject)
            {
                string path = AnimationUtility.CalculateTransformPath(gameObject.transform, root);
                if (!component) return path + "/GameObject";
                var instances = gameObject.GetComponents(component.GetType());
                string suffix = instances.Length > 1 ? "[" + Array.IndexOf(instances, component) + "]" : "";
                return path + "/" + component.GetType().Name + suffix;
            }
            // Stable across two independent loads, including a controller shared
            // by several components. Instance IDs are local to a single load.
            if (!assets.TryGetValue(target, out int id))
            {
                assets.Add(target, id = assets.Count);
                if (target is VRCExpressionsMenu or VRCExpressionParameters) pending.Enqueue(target);
            }
            return target.GetType().Name + "#" + id;
        }

        while (pending.Count != 0)
        {
            var script = pending.Dequeue();
            string owner = Reference(script);
            using var serialized = new SerializedObject(script);
            using var p = serialized.GetIterator();
            bool enter = true;
            while (p.Next(enter))
            {
                enter = false;
                if (p.depth == 0 && p.name is "m_ObjectHideFlags" or "m_CorrespondingSourceObject" or
                    "m_PrefabInstance" or "m_PrefabAsset" or "m_GameObject" or "m_EditorHideFlags" or
                    "m_Script" or "m_EditorClassIdentifier" or "blueprintId") continue;
                if (p.depth == 0 && p.name == "m_Name" && script is MonoBehaviour) continue;
                string key = owner + "." + p.propertyPath;
                object value;
                switch (p.propertyType)
                {
                    case SerializedPropertyType.Boolean: value = p.boolValue; break;
                    case SerializedPropertyType.String: value = p.stringValue; break;
                    case SerializedPropertyType.Float: value = p.doubleValue; break;
                    case SerializedPropertyType.Integer: value = p.longValue; break;
                    case SerializedPropertyType.Enum:
                    case SerializedPropertyType.ArraySize: value = p.intValue; break;
                    case SerializedPropertyType.ObjectReference: value = Reference(p.objectReferenceValue); break;
                    default:
                        if (!p.hasChildren && p.propertyType != SerializedPropertyType.Generic)
                            throw new InvalidDataException($"Unhandled {p.propertyType} in {key}.");
                        value = p.type;
                        enter = true;
                        break;
                }
                values.Add(key, value);
            }
        }
    }

    public string[] Differences(ScriptFields other) =>
        values.Keys.Union(other.values.Keys).Where(key => !values.TryGetValue(key, out var a) ||
            !other.values.TryGetValue(key, out var b) || !Equals(a, b)).OrderBy(key => key, StringComparer.Ordinal).ToArray();
}
