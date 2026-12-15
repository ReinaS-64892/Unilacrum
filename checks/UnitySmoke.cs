using System;
using System.IO;
using UnityEngine;
using Unilacrum;
using Unilacrum.Unity;

public static class UnitySmoke
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        using var stream = File.OpenRead(Path.Combine(Application.dataPath, "..", "room.ulac"));
        var scene = ScenePackage.Read(stream);
        var parent = new GameObject("Placement");
        Check(parent.AddComponent<UnilacrumLoader>() != null, "loader component");
        parent.transform.localScale = Vector3.one * 2;
        parent.transform.rotation = Quaternion.Euler(0, 90, 0);
        var result = UnityScene.Export(scene, parent.transform);
        using (result)
        {
            var left = result.IdMap["left"];
            var right = result.IdMap["right"];
            Check(left.transform.parent == result.IdMap["room"].transform, "hierarchy");
            Check(left.transform.position == parent.transform.TransformPoint(Vector3.left * 1.5f), "placement");
            Check(right.transform.localPosition == Vector3.right * 1.5f, "right position");
            var mesh = left.GetComponent<MeshFilter>().sharedMesh;
            Check(mesh == right.GetComponent<MeshFilter>().sharedMesh, "mesh sharing");
            var vertices = mesh.vertices;
            var faces = mesh.triangles;
            Check(vertices.Length == 4 && faces.Length == 12 && mesh.normals.Length == 4, "geometry");
            Check(mesh.bounds.size == Vector3.one * 2, "bounds");
            var center = (vertices[0] + vertices[1] + vertices[2] + vertices[3]) / 4;
            for (int i = 0; i < faces.Length; i += 3)
            {
                var a = vertices[faces[i]];
                var b = vertices[faces[i + 1]];
                var c = vertices[faces[i + 2]];
                Check(Vector3.Dot(Vector3.Cross(b - a, c - a), a - center) > 0, "inward face");
            }
            var mat = left.GetComponent<MeshRenderer>().sharedMaterial;
            Check(mat == right.GetComponent<MeshRenderer>().sharedMaterial, "material sharing");
            Check(mat.GetColor("_Color") == new Color(1, .25f, .125f, 1), "color");
        }
        Check(parent && parent.transform.childCount == 0, "cleanup");
        var attributes = new SceneDocument();
        attributes.AddNode("root", "Parent").Active = false;
        var child = attributes.AddNode("child", "Child", "root");
        child.Tag = "Player";
        child.Layer = 5;
        using (var placement = UnityScene.Export(attributes, parent.transform))
        {
            var copy = UnityScene.Import(placement.Roots).Document.Nodes;
            Check(!copy[0].Active && copy[1].Active && copy[1].Layer == 5 && copy[1].Tag == "Player",
                "activeSelf, tag or layer");
            placement.IdMap["child"].isStatic = true;
            try
            {
                UnityScene.Import(placement.Roots);
                throw new InvalidOperationException("Static mask silently lost");
            }
            catch (NotSupportedException)
            {
                Check(UnityScene.Import(placement.Roots, LossPolicy.AllowLoss).Diagnostics.Count == 1,
                    "missing static mask diagnostic");
            }
        }
        child.StaticFlags = 2;
        try
        {
            using var unsupported = UnityScene.Export(attributes, parent.transform);
            throw new InvalidOperationException("Static mask silently approximated");
        }
        catch (NotSupportedException)
        {
            Check(parent.transform.childCount == 0, "missing static writer created objects");
        }
        var linked = new SceneDocument();
        linked.AddPrefabInstance(42, new string('a', 32));
        try
        {
            using var unsupported = UnityScene.Export(linked, parent.transform);
            throw new InvalidOperationException("Silently dropped prefab instance");
        }
        catch (NotSupportedException)
        {
            Check(parent.transform.childCount == 0, "unsupported prefab created objects");
        }
        scene.Nodes[0].AddComponent(114, -50, "MonoBehaviour");
        try
        {
            using var unsupported = UnityScene.Export(scene, parent.transform);
            throw new InvalidOperationException("Silently dropped component");
        }
        catch (NotSupportedException)
        {
            Check(parent.transform.childCount == 0, "unsupported component created objects");
        }
        UnityEngine.Object.DestroyImmediate(parent);
        Debug.Log("UNILACRUM_SMOKE_OK " + Application.unityVersion);
    }
}
