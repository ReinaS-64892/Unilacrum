// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Run only in the disposable projects created by test-yaml.sh.
public static class YamlFixture
{
    public static void Create()
    {
        EditorSettings.serializationMode = SerializationMode.ForceText;
        ReportFixture.Create();
        var mesh = new Mesh
        {
            name = "Triangle",
            vertices = new[] { Vector3.zero, Vector3.up, Vector3.right },
            triangles = new[] { 0, 1, 2 }
        };
        AssetDatabase.CreateAsset(mesh, "Assets/Triangle.asset");
        AssetDatabase.SaveAssets();
    }

    public static void Check()
    {
        var expected = File.ReadAllLines(Path.Combine(Application.dataPath, "..", "ids.txt"));
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Linked.prefab");
        var renderer = prefab.GetComponent<MeshRenderer>();
        var material = AssetDatabase.LoadAssetAtPath<Material>("Assets/Color.mat");
        if (!material || !renderer || renderer.sharedMaterial != material ||
            !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(renderer, out string source, out long sourceId) ||
            !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out string target, out long targetId) ||
            source != expected[0] || sourceId.ToString() != expected[1] ||
            target != expected[2] || targetId.ToString() != expected[3])
            throw new InvalidDataException("Prefab material reference or identity changed.");

        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Triangle.asset");
        if (!mesh || mesh.vertexCount != 3 || mesh.vertices[1] != Vector3.up || mesh.triangles[2] != 2)
            throw new InvalidDataException("Mesh data changed.");

        var scene = EditorSceneManager.OpenScene("Assets/Hierarchy.unity");
        var roots = scene.GetRootGameObjects();
        if (roots.Length != 1 || roots[0].name != "Root" || roots[0].transform.childCount != 1 ||
            roots[0].transform.GetChild(0).localPosition != new Vector3(1, 2, 3))
            throw new InvalidDataException("Scene hierarchy changed.");
        Debug.Log("UNILACRUM_YAML_OK " + Application.unityVersion);
    }
}
