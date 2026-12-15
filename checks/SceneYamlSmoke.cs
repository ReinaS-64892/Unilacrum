using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class SceneYamlSmoke
{
    private static void Check(GameObject root)
    {
        if (!root || root.name != "Room" || root.transform.childCount != 3)
            throw new InvalidDataException("Unexpected Room hierarchy.");
        var lamp = root.transform.GetChild(0);
        var left = root.transform.GetChild(1);
        var right = root.transform.GetChild(2);
        if (lamp.name != "Lamp" || lamp.localPosition != new Vector3(1, 2, 0) ||
            left.localPosition != Vector3.left * 1.5f || right.localPosition != Vector3.right * 1.5f)
            throw new InvalidDataException("Child order or local transforms changed.");
        var mesh = left.GetComponent<MeshFilter>().sharedMesh;
        var material = left.GetComponent<MeshRenderer>().sharedMaterial;
        if (!mesh || mesh != right.GetComponent<MeshFilter>().sharedMesh ||
            mesh.vertexCount != 4 || mesh.vertices[0] != Vector3.up ||
            mesh.triangles.Length != 12 || mesh.triangles[1] != 2 ||
            mesh.bounds.size != Vector3.one * 2)
            throw new InvalidDataException("Unexpected mesh or shared reference.");
        if (!material || material != right.GetComponent<MeshRenderer>().sharedMaterial ||
            material.shader.name != "Unlit/Color" || material.color != new Color(1, .25f, .125f, 1))
            throw new InvalidDataException("Unexpected material or shared reference.");
    }

    public static void Create()
    {
        YamlFixture.Create();
        var root = new GameObject("Bridge");
        root.AddComponent<MeshFilter>().sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Triangle.asset");
        root.AddComponent<MeshRenderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Color.mat");
        PrefabUtility.SaveAsPrefabAsset(root, "Assets/Bridge.prefab");
    }

    public static void Run()
    {
        Check(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Room.prefab"));
        var scene = EditorSceneManager.OpenScene("Assets/Room.unity");
        Check(scene.GetRootGameObjects()[0]);
        var hierarchy = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Root.prefab");
        var child = hierarchy.transform.GetChild(0);
        if (child.name != "Child" || child.localPosition != new Vector3(1, 2, 3) ||
            Quaternion.Angle(child.localRotation, Quaternion.Euler(35, 60, 15)) > .05f)
            throw new InvalidDataException("Unity-authored hierarchy changed.");
        var bridge = EditorSceneManager.OpenScene("Assets/Bridge.unity").GetRootGameObjects()[0];
        var mesh = bridge.GetComponent<MeshFilter>().sharedMesh;
        var material = bridge.GetComponent<MeshRenderer>().sharedMaterial;
        if (bridge.name != "Bridge" || !mesh || mesh.vertices[1] != Vector3.up ||
            mesh.triangles.Length != 3 || !material || material.color != Color.white)
            throw new InvalidDataException("Unity-authored rendering data changed.");
        Debug.Log("UNILACRUM_SCENE_YAML_OK " + Application.unityVersion);
    }
}
