// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class SceneYamlSmoke
{
    public static void Create()
    {
        YamlFixture.Create();
        var root = new GameObject("Bridge");
        root.AddComponent<MeshFilter>().sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Triangle.asset");
        var a = root.AddComponent<UnilacrumProbe>();
        root.AddComponent<MeshRenderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Color.mat");
        var b = root.AddComponent<UnilacrumProbe>();
        a.label = "001: 光";
        a.samples = new[] { 42, -7, 0 };
        a.target = root.GetComponent<MeshRenderer>();
        a.anchor = root.transform;
        a.other = b;
        b.other = a;
        PrefabUtility.SaveAsPrefabAsset(root, "Assets/Bridge.prefab");

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var light = new GameObject("Sun").AddComponent<Light>();
        light.type = LightType.Directional;
        RenderSettings.sun = light;
        RenderSettings.fog = true;
        RenderSettings.fogDensity = .03125f;
        var linked = new GameObject("Linked");
        linked.AddComponent<MeshFilter>().sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Triangle.asset");
        var renderer = linked.AddComponent<MeshRenderer>();
        var color = AssetDatabase.LoadAssetAtPath<Material>("Assets/Color.mat");
        renderer.sharedMaterials = new[] { color, null, color };
        renderer.enabled = false;
        renderer.receiveShadows = false;
        EditorSceneManager.SaveScene(scene, "Assets/Settings.unity");
    }

    public static void Run()
    {
        RoomFixture.Check(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Room.prefab"));
        var scene = EditorSceneManager.OpenScene("Assets/Room.unity");
        RoomFixture.Check(scene.GetRootGameObjects()[0]);
        var hierarchy = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Root.prefab");
        var child = hierarchy.transform.GetChild(0);
        if (hierarchy.activeSelf || !child.gameObject.activeSelf || child.tag != "Player" ||
            child.gameObject.layer != 5 || GameObjectUtility.GetStaticEditorFlags(child.gameObject) !=
            (StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic))
            throw new InvalidDataException("GameObject attributes changed.");
        if (child.name != "Child" || child.localPosition != new Vector3(1, 2, 3) ||
            Quaternion.Angle(child.localRotation, Quaternion.Euler(35, 60, 15)) > .05f)
            throw new InvalidDataException("Unity-authored hierarchy changed.");
        var bridge = EditorSceneManager.OpenScene("Assets/Bridge.unity").GetRootGameObjects()[0];
        var probes = bridge.GetComponents<UnilacrumProbe>();
        if (probes.Length != 2 || probes[0].label != "001: 光" ||
            probes[0].samples.Length != 3 || probes[0].samples[1] != -7 ||
            probes[0].target != bridge.GetComponent<MeshRenderer>() || probes[0].anchor != bridge.transform ||
            probes[0].other != probes[1] || probes[1].other != probes[0])
            throw new InvalidDataException("Script data or component reference changed.");
        var mesh = bridge.GetComponent<MeshFilter>().sharedMesh;
        var material = bridge.GetComponent<MeshRenderer>().sharedMaterial;
        if (bridge.name != "Bridge" || !mesh || mesh.vertices[1] != Vector3.up ||
            mesh.triangles.Length != 3 || !material || material.color != Color.white)
            throw new InvalidDataException("Unity-authored rendering data changed.");
        var roots = EditorSceneManager.OpenScene("Assets/Settings.unity").GetRootGameObjects();
        if (!RenderSettings.fog || RenderSettings.fogDensity != .03125f ||
            !RenderSettings.sun || RenderSettings.sun != roots[0].GetComponent<Light>())
            throw new InvalidDataException("Render settings or Sun reference changed.");
        var renderer = roots[1].GetComponent<MeshRenderer>();
        var slots = renderer.sharedMaterials;
        if (renderer.enabled || renderer.receiveShadows || slots.Length != 3 || slots[1] ||
            !slots[0] || slots[0] != slots[2] || slots[0] != AssetDatabase.LoadAssetAtPath<Material>("Assets/Color.mat") ||
            roots[1].GetComponent<MeshFilter>().sharedMesh != AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Triangle.asset"))
            throw new InvalidDataException("Linked rendering changed.");
        Debug.Log("UNILACRUM_SCENE_YAML_OK " + Application.unityVersion);
    }
}
