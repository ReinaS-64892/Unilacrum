using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Only run in a fresh temporary fixture project.
public static class ReportFixture
{
    public static void Create()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var root = new GameObject("Root");
        var child = new GameObject("Child");
        child.transform.SetParent(root.transform);
        child.transform.localPosition = new Vector3(1, 2, 3);
        child.transform.localRotation = Quaternion.Euler(35, 60, 15);
        EditorSceneManager.SaveScene(scene, "Assets/Hierarchy.unity");
        root.AddComponent<MeshFilter>();
        PrefabUtility.SaveAsPrefabAsset(root, "Assets/Partial.prefab");
        AssetDatabase.CreateAsset(new Material(Shader.Find("Unlit/Color")), "Assets/Color.mat");
        AssetDatabase.SaveAssets();
    }
}
