// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

public static class VerifyBeacon
{
    static bool HasBeaconColor(Material material)
    {
        var teal = new Color(.05f, .8f, .7f, 1);
        if (material.HasProperty("_Color"))
            return material.GetColor("_Color") == teal;
        // The null graphics device can hide shader properties in batch mode.
        using var saved = new SerializedObject(material);
        using var colors = saved.FindProperty("m_SavedProperties.m_Colors");
        if (colors == null || colors.arraySize != 1) return false;
        using var entry = colors.GetArrayElementAtIndex(0);
        return entry.FindPropertyRelative("first").stringValue == "_Color" &&
            entry.FindPropertyRelative("second").colorValue == teal;
    }

    public static void Run()
    {
        var bundle = AssetBundle.LoadFromFile("UnilacrumBeaconDirect.vrca");
        if (!bundle) throw new InvalidDataException("Cannot load Beacon.");
        try
        {
            var path = bundle.GetAllAssetNames().Single();
            if (!System.Text.RegularExpressions.Regex.IsMatch(path, @"^assets/prefab-id-v1_avtr_[0-9a-f-]{36}_[0-9]{10}\.prefab$"))
                throw new InvalidDataException("Unexpected avatar path " + path);
            if (bundle.name != Path.GetFileName(path) + ".unity3d" || bundle.isStreamedSceneAssetBundle ||
                !bundle.Contains(Path.GetFileNameWithoutExtension(path)))
                throw new InvalidDataException("Unexpected Beacon container " + bundle.name);
            Debug.Log("BEACON_PATH " + path);
            var root = bundle.LoadAsset<GameObject>(path);
            if (!root || !root.activeSelf || root.name != Path.GetFileNameWithoutExtension(path))
                throw new InvalidDataException("Cannot resolve the active Beacon prefab.");
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            var animator = root.GetComponent<Animator>();
            if (!root.GetComponent<VRC.SDK3.VRCTestMarker>() || !root.GetComponent<VRC.Core.PipelineManager>() ||
                !descriptor || !descriptor.enabled || descriptor.ViewPosition != new Vector3(0, 1.4f, .2f))
                throw new InvalidDataException("Missing Local Test components or incorrect viewpoint.");
            if (descriptor.baseAnimationLayers == null || descriptor.specialAnimationLayers == null ||
                descriptor.VisemeBlendShapes == null || descriptor.Name == null ||
                descriptor.unityVersion == null || descriptor.sdkVersion == null)
                throw new InvalidDataException("Uninitialized descriptor fields can prevent avatar attachment.");
            if (!animator || !animator.enabled || !animator.avatar || !animator.avatar.isValid || animator.isHuman)
                throw new InvalidDataException("Expected an active Generic Animator.");
            var body = root.transform.Find("Body");
            if (!body || !body.gameObject.activeSelf || !body.TryGetComponent(out MeshFilter filter) ||
                !body.TryGetComponent(out MeshRenderer renderer) || !renderer.enabled)
                throw new InvalidDataException("Missing Beacon renderer.");
            var mesh = filter.sharedMesh;
            var material = renderer.sharedMaterial;
            if (!mesh || mesh.vertexCount != 6 || mesh.subMeshCount != 1 || mesh.GetIndexCount(0) != 24 ||
                mesh.bounds.center != Vector3.zero || mesh.bounds.extents != Vector3.one ||
                body.localPosition != new Vector3(0, .75f, 0) || body.localScale != new Vector3(.4f, .75f, .3f))
                throw new InvalidDataException("Unexpected Beacon geometry.");
            if (!material || !material.shader || material.shader.name != "Unilacrum/Beacon" || !HasBeaconColor(material))
                throw new InvalidDataException("Missing Beacon shader or incorrect color.");
            Debug.Log($"BEACON_SHADER {material.shader.name} teal=True");
            Debug.Log("BEACON_DIRECT_OK");
        }
        finally { bundle.Unload(true); }
    }
}
