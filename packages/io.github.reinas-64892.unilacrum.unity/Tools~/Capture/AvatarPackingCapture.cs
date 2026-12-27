// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build.Content;
using UnityEditor.Build.Reporting;
using UnityEngine;
using F = Unilacrum.SnapshotField;
using Object = UnityEngine.Object;

namespace Unilacrum.VRChat
{
    // The SDK serializes a temporary prefab, whose identifiers differ from
    // the scene's. Collect only identities. All values come from AvatarCapture.
    internal sealed class AvatarPackingCapture
    {
        readonly GameObject clone;
        readonly string blueprint;
        readonly Dictionary<Object, string> hierarchy = new();
        readonly Dictionary<string, ObjectIdentifier> dependencies = new();
        Dictionary<string, ObjectIdentifier> prefab;
        string imported;
        GUID guid;

        internal AvatarPackingCapture(GameObject clone, string blueprint) =>
            (this.clone, this.blueprint) = (clone, blueprint);

        static void Record(Dictionary<string, ObjectIdentifier> ids, string key, Object obj)
        {
            if (obj && EditorUtility.IsPersistent(obj) &&
                ObjectIdentifier.TryGetObjectIdentifier(obj, out ObjectIdentifier id) && id.guid != default)
                ids[key] = id;
        }

        internal void Identify(string key, Object obj)
        {
            if (obj is GameObject or Component && !EditorUtility.IsPersistent(obj)) hierarchy.Add(obj, key);
            else Record(dependencies, key, obj);
            if (obj is not (MonoBehaviour or ScriptableObject)) return;
            var type = obj.GetType();
            string script = $"MonoScript/{type.Assembly.GetName().Name}.dll/{type.Namespace}/{type.Name}";
            if (!dependencies.ContainsKey(script))
                Record(dependencies, script, obj is MonoBehaviour behaviour
                    ? MonoScript.FromMonoBehaviour(behaviour) : MonoScript.FromScriptableObject((ScriptableObject)obj));
        }

        internal void OnAssetsImported(string[] paths)
        {
            foreach (string path in paths)
            {
                if (!clone || !Regex.IsMatch(Path.GetFileName(path),
                    @"\Aprefab-id-v1_" + Regex.Escape(blueprint) + @"_[0-9]{10}\.prefab\z")) continue;
                imported = path;
                prefab = null;
                try
                {
                    guid = AssetDatabase.GUIDFromAssetPath(path);
                    var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    if (!root || !root.TryGetComponent<VRC.Core.PipelineManager>(out var manager) ||
                        manager.blueprintId != blueprint) continue;
                    var source = clone.GetComponentsInChildren<Transform>(true);
                    var target = root.GetComponentsInChildren<Transform>(true);
                    if (source.Length != target.Length) continue;
                    var ids = new Dictionary<string, ObjectIdentifier>();
                    void Pair(Object original, Object persisted)
                    {
                        if (hierarchy.TryGetValue(original, out var key)) Record(ids, key, persisted);
                    }
                    // Match siblings and components by position, including repeated
                    // names/types. A changed hierarchy invalidates the entire pairing.
                    for (int i = 0; i < source.Length; i++)
                    {
                        if (source[i].childCount != target[i].childCount ||
                            i != 0 && source[i].name != target[i].name) return;
                        Pair(source[i].gameObject, target[i].gameObject);
                        var a = source[i].GetComponents<Component>();
                        var b = target[i].GetComponents<Component>();
                        if (a.Length != b.Length) return;
                        for (int j = 0; j < a.Length; j++)
                        {
                            if (!a[j] || !b[j] || a[j].GetType() != b[j].GetType()) return;
                            Pair(a[j], b[j]);
                        }
                    }
                    prefab = ids;
                }
                catch (Exception)
                {
                    // Optional identity lookup must never abort an SDK import.
                    Debug.LogWarning("一時 Prefab の識別子を取得できませんでした。独自の採番を使用します。");
                }
            }
        }

        internal ObjectSnapshot Finish()
        {
            if (prefab == null) return null;
            var report = BuildReport.GetLatestReport();
            if (!report || report.summary.result != BuildResult.Succeeded || report.summary.totalErrors != 0 ||
                report.summary.platform != BuildTarget.StandaloneWindows64) return null;
            var files = report.GetFiles().Where(f => f.role == "AssetBundle").ToArray();
            string name = Path.GetFileName(imported);
            if (files.Length != 1 || files[0].size == 0 ||
                Path.GetFileName(files[0].path) != name + ".unity3d") return null;
            // Bind the report to this import, not just to its filename. The
            // Writer accepts calculated IDs only if they occur in this file.
            var matches = report.packedAssets.Select(p => p.contents).Where(rows => rows.Any(a =>
                a.type == typeof(GameObject) && a.sourceAssetGUID == guid && a.sourceAssetPath == imported)).ToArray();
            if (matches.Length != 1) return null;
            var objects = prefab.Concat(dependencies).Select(pair => F.Group("data", "ObjectIdentifier", new[] {
                F.Scalar("key", "string", pair.Key), F.Scalar("guid", "string", pair.Value.guid.ToString()),
                F.Scalar("fileType", "int", (int)pair.Value.fileType),
                F.Scalar("local", "long", pair.Value.localIdentifierInFile)
            }));
            Debug.Log($"ULAC_PACKING prefab={prefab.Count} dependencies={dependencies.Count} packed={matches[0].Length}");
            return new ObjectSnapshot("AvatarPacking", "BuildReport", new[] {
                F.Scalar("name", "string", Path.GetFileNameWithoutExtension(name)),
                F.Group("objects", "vector", objects, "ObjectIdentifier"),
                F.Group("packed", "vector", matches[0].Select(a => F.Scalar("data", "long", a.id)), "long")
            });
        }
    }
}
