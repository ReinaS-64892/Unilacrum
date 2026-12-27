// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
// Test-only editor entry point, staged in Assets/Editor by the report runner.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Unilacrum;
using Unilacrum.Unity;

public static class UnilacrumProjectProbe
{
    [Serializable]
    private class Entry
    {
        public string path, status, detail;
        public int nodes;
        public string[] losses = Array.Empty<string>();
    }

    [Serializable]
    private class Report
    {
        public string editor = Application.unityVersion;
        public List<Entry> entries = new List<Entry>();
    }

    public static void Run()
    {
        var root = Directory.GetParent(Application.dataPath).FullName;
        var report = new Report();
        foreach (string path in File.ReadAllLines(Path.Combine(root, "targets.txt")))
        {
            var entry = new Entry { path = path, status = "failed" };
            report.entries.Add(entry);
            try
            {
                switch (Path.GetExtension(path).ToLowerInvariant())
                {
                    case ".unity":
                        var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                        if (!scene.IsValid() || !scene.isLoaded) throw new IOException("Scene not loaded");
                        Compare(scene.GetRootGameObjects(), entry);
                        break;
                    case ".prefab":
                    case ".fbx":
                        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                        if (!asset) throw new IOException("GameObject asset not loaded");
                        Compare(new[] { asset }, entry);
                        break;
                    case ".mat":
                    case ".asset":
                        var main = AssetDatabase.LoadMainAssetAtPath(path);
                        if (!main || (path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) && !(main is Material)))
                            throw new IOException("Main asset not loaded");
                        entry.detail = main.GetType().FullName;
                        entry.status = "unityOnly";
                        break;
                    default:
                        entry.status = "skipped";
                        entry.detail = "Outside round-trip scope";
                        break;
                }
            }
            catch (Exception ex)
            {
                entry.status = "failed";
                entry.detail = ex.ToString();
            }
        }
        File.WriteAllText(Path.Combine(root, "probe.json"), JsonUtility.ToJson(report, true));
    }

    private static void Compare(GameObject[] roots, Entry entry)
    {
        // Stable sibling-index paths make diagnostics useful across editor versions.
        var ids = new Dictionary<string, GameObject>();
        var pending = new Queue<(string path, GameObject obj)>();
        for (int i = 0; i < roots.Length; i++) pending.Enqueue(($"/{i}", roots[i]));
        while (pending.Count > 0)
        {
            var (path, obj) = pending.Dequeue();
            ids.Add(path, obj);
            for (int i = 0; i < obj.transform.childCount; i++)
                pending.Enqueue(($"{path}/{i}", obj.transform.GetChild(i).gameObject));
        }
        var imported = UnityScene.Import(roots, LossPolicy.AllowLoss, ids,
            obj => unchecked((uint)GameObjectUtility.GetStaticEditorFlags(obj)));
        entry.losses = imported.Diagnostics.ToArray();
        entry.nodes = imported.Document.Nodes.Count;
        using var stream = new MemoryStream();
        ScenePackage.Write(stream, imported.Document);
        stream.Position = 0;
        using var result = UnityScene.Export(ScenePackage.Read(stream), null, null,
            (obj, flags) => GameObjectUtility.SetStaticEditorFlags(obj, unchecked((StaticEditorFlags)flags)));
        if (roots.Length != result.Roots.Count) throw new IOException("Root count mismatch");
        var queue = new Queue<(Transform original, Transform copy, string path)>();
        for (int i = 0; i < roots.Length; i++)
            queue.Enqueue((roots[i].transform, result.Roots[i].transform, $"/{i}"));
        int visited = 0;
        while (queue.Count > 0)
        {
            var (a, b, path) = queue.Dequeue();
            visited++;
            if (a.gameObject.activeSelf != b.gameObject.activeSelf || a.tag != b.tag ||
                a.gameObject.layer != b.gameObject.layer ||
                GameObjectUtility.GetStaticEditorFlags(a.gameObject) != GameObjectUtility.GetStaticEditorFlags(b.gameObject))
                throw new IOException($"GameObject attributes differ at {path}");
            var posDelta = Vector3.Distance(a.localPosition, b.localPosition);
            var scaleDelta = Vector3.Distance(a.localScale, b.localScale);
            var angle = Quaternion.Angle(a.localRotation, b.localRotation);
            if (a.name != b.name || a.childCount != b.childCount ||
                !(posDelta <= 1e-5f && scaleDelta <= 1e-5f && angle <= .05f))
                throw new IOException($"Mismatch at {path}: '{a.name}' / '{b.name}', " +
                    $"children {a.childCount}/{b.childCount}, position Δ{posDelta}, scale Δ{scaleDelta}, angle Δ{angle}°");
            for (int i = 0; i < a.childCount; i++)
                queue.Enqueue((a.GetChild(i), b.GetChild(i), $"{path}/{i}"));
        }
        if (visited != entry.nodes) throw new IOException("Node count mismatch");
        entry.status = entry.losses.Length == 0 ? "matched" : "partial";
    }
}
