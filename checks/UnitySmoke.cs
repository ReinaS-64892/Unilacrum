// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using UnityEngine;
using Unilacrum;
using Unilacrum.Unity;
using static Unilacrum.ComponentValue;

public static class UnitySmoke
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        Check(typeof(SceneDocument).Assembly.GetName().Name == "Unilacrum.Exchange", "exchange assembly");
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            Check(assembly.GetName().Name is not ("Unilacrum" or "Unilacrum.AssetBundle" or "Unilacrum.AvatarWriter"),
                "external assembly loaded in Unity");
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
            var references = new SceneDocument();
            var node = references.AddNode("linked", "Linked");
            node.AddComponent(33, 30, "MeshFilter", ("m_Mesh", Reference(43)));
            node.AddComponent(23, 31, "MeshRenderer", ("m_Enabled", Text("0")),
                ("m_Materials", Sequence(Reference(21), Reference(0), Reference(21))));
            UnityEngine.Object Resolve(ResourceReference link) => link.FileId switch
            {
                43 => mesh, 21 => mat, _ => throw new InvalidOperationException("Unexpected resource")
            };
            using (var restored = UnityScene.Export(references, parent.transform, null, null, Resolve))
            {
                var renderer = restored.Roots[0].GetComponent<MeshRenderer>();
                var slots = renderer.sharedMaterials;
                Check(!renderer.enabled && slots.Length == 3 && slots[0] == mat && !slots[1] && slots[2] == mat,
                    "linked material slots");
                Check(renderer.GetComponent<MeshFilter>().sharedMesh == mesh, "linked mesh");
            }
            Check(mesh && mat, "borrowed resources destroyed");
            var count = parent.transform.childCount;
            try
            {
                using var invalid = UnityScene.Export(references, parent.transform, null, null, _ => null);
                throw new Exception("Missing resource not detected");
            }
            catch (InvalidOperationException)
            {
                Check(parent.transform.childCount == count, "unresolved linked resource cleanup");
            }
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
        var global = new SceneDocument();
        global.AddSetting(SceneSettingKind.RenderSettings, 2, Mapping(("m_Fog", Text("1"))));
        try
        {
            using var unsupported = UnityScene.Export(global, parent.transform);
            throw new InvalidOperationException("Silently dropped scene settings");
        }
        catch (NotSupportedException)
        {
            Check(parent.transform.childCount == 0, "scene settings changed placement");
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
