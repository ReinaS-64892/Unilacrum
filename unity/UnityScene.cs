using System;
using System.Collections.Generic;
using UnityEngine;
using N = System.Numerics;

namespace Unilacrum.Unity
{
    public enum LossPolicy { Strict, AllowLoss }

    public sealed class ExportResult
    {
        public IReadOnlyList<GameObject> Roots { get; }
        public IReadOnlyDictionary<string, GameObject> IdMap { get; }

        internal ExportResult(List<GameObject> roots, Dictionary<string, GameObject> map)
        {
            Roots = roots.AsReadOnly();
            IdMap = map;
        }
    }

    public sealed class ImportResult
    {
        public SceneDocument Document { get; }
        public IReadOnlyList<string> Diagnostics { get; }

        internal ImportResult(SceneDocument scene, List<string> diagnostics)
        {
            Document = scene;
            Diagnostics = diagnostics.AsReadOnly();
        }
    }

    // Call from the Unity main thread during play. Only local TRS and names are mapped.
    public static class UnityScene
    {
        public static ExportResult Export(SceneDocument scene, Transform parent = null)
        {
            var ordered = scene.Validate();
            var map = new Dictionary<string, GameObject>();
            var roots = new List<GameObject>();
            try
            {
                foreach (var node in ordered)
                {
                    var target = node.ParentId == null ? parent : map[node.ParentId].transform;
                    var obj = new GameObject(node.Name);
                    map.Add(node.Id, obj);
                    if (node.ParentId == null) roots.Add(obj);
                    var t = obj.transform;
                    t.SetParent(target, false);
                    var p = node.LocalPosition;
                    var q = node.LocalRotation;
                    var s = node.LocalScale;
                    t.localPosition = new Vector3(p.X, p.Y, p.Z);
                    t.localRotation = new Quaternion(q.X, q.Y, q.Z, q.W);
                    t.localScale = new Vector3(s.X, s.Y, s.Z);
                }
                return new ExportResult(roots, map);
            }
            catch
            {
                foreach (var obj in map.Values)
                    if (obj) UnityEngine.Object.Destroy(obj);
                throw;
            }
        }

        public static ImportResult Import(IEnumerable<GameObject> roots,
            LossPolicy policy = LossPolicy.Strict, IReadOnlyDictionary<string, GameObject> idMap = null)
        {
            var scene = new SceneDocument { SourceUnityVersion = Application.unityVersion };
            var diagnostics = new List<string>();
            var ids = new Dictionary<GameObject, string>();
            if (idMap != null)
                foreach (var pair in idMap)
                    if (pair.Value) ids.Add(pair.Value, pair.Key);

            var visited = new HashSet<GameObject>();
            var queue = new Queue<(GameObject obj, string parent)>();
            foreach (var root in roots) queue.Enqueue((root, null));
            while (queue.Count > 0)
            {
                var (obj, parent) = queue.Dequeue();
                if (!obj || !visited.Add(obj))
                    throw new ArgumentException("Missing or overlapping roots.", nameof(roots));
                if (!ids.TryGetValue(obj, out string id)) id = Guid.NewGuid().ToString("N");
                foreach (var component in obj.GetComponents<Component>())
                {
                    if (component && component.GetType() == typeof(Transform)) continue;
                    string type = component ? component.GetType().FullName : "missing script";
                    diagnostics.Add($"{id}: unsupported component {type}");
                }
                if (!obj.activeSelf) diagnostics.Add($"{id}: inactive state omitted");
                if (obj.layer != 0) diagnostics.Add($"{id}: layer omitted");
                if (obj.tag != "Untagged") diagnostics.Add($"{id}: tag omitted");
                if (obj.isStatic) diagnostics.Add($"{id}: static flag omitted");
                if (policy != LossPolicy.AllowLoss && diagnostics.Count > 0)
                    throw new NotSupportedException(diagnostics[0]);

                var node = scene.AddNode(id, obj.name, parent);
                var t = obj.transform;
                var p = t.localPosition;
                var q = t.localRotation;
                var s = t.localScale;
                node.LocalPosition = new N.Vector3(p.x, p.y, p.z);
                node.LocalRotation = new N.Quaternion(q.x, q.y, q.z, q.w);
                node.LocalScale = new N.Vector3(s.x, s.y, s.z);
                for (int i = 0; i < t.childCount; i++)
                    queue.Enqueue((t.GetChild(i).gameObject, id));
            }
            scene.Validate();
            return new ImportResult(scene, diagnostics);
        }
    }
}
