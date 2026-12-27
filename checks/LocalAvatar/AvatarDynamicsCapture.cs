// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEngine.Animations;
using Unilacrum;
using Unilacrum.Editor;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.Constraint.Components;
using VRC.SDK3.Dynamics.Contact.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;
using Object = UnityEngine.Object;

// Installed next to CaptureAvatar in a disposable SDK project.
public static class AvatarDynamicsCapture
{
    static bool Supported(Component c) => c is
        Camera or Light or AudioSource or VRCSpatialAudioSource or VRCStation or Rigidbody or SpringJoint or BoxCollider or
        VRCPhysBone or VRCPhysBoneCollider or VRCContactSender or VRCContactReceiver or VRCHeadChop or
        VRCPositionConstraint or VRCRotationConstraint or VRCScaleConstraint or VRCParentConstraint or
        VRCAimConstraint or VRCLookAtConstraint or ParticleSystem or ParticleSystemRenderer or
        PositionConstraint or RotationConstraint or ScaleConstraint or ParentConstraint or AimConstraint or LookAtConstraint;

    static bool IncludeNative(string name) =>
        name is not ("m_ObjectHideFlags" or "m_CorrespondingSourceObject" or "m_PrefabInstance" or
            "m_PrefabAsset" or "m_GameObject" or "m_EditorHideFlags" or "m_Script" or "m_Name" or
            "m_EditorClassIdentifier" or
            "m_ScaleInLightmap" or "m_ReceiveGI" or "m_PreserveUVs" or "m_IgnoreNormalsForChartDetection" or
            "m_ImportantGI" or "m_StitchLightmapSeams" or "m_SelectedEditorRenderState" or "m_MinimumChartSize" or
            "m_AutoUVMaxDistance" or "m_AutoUVMaxAngle" or "m_LightmapParameters" or "m_IsLocked" or
            "m_FOVAxisMode" or "m_ShadowRadius" or "m_ShadowAngle");

    public static void Capture(AvatarCapture build, SceneDocument doc, GameObject root, IReadOnlyDictionary<Transform, string> nodes,
        Func<Material, string> materialId, Func<Mesh, string> meshId, Func<Texture2D, string> textureId,
        Func<AudioClip, string> audioId, Func<RuntimeAnimatorController, string> controllerId,
        Func<RenderTexture, string> targetId)
    {
        // Register all components before capturing any references. Bones and
        // colliders may refer to each other or share the same GameObject.
        var components = root.GetComponentsInChildren<Component>(true).Where(Supported).ToArray();
        var ids = components.Select((c, i) => (c, key: "AvatarComponent." + i)).ToDictionary(x => x.c, x => x.key);
        if (build.Identify != null)
            foreach (var pair in ids) build.Identify(pair.Value, pair.Key);
        var owners = doc.Nodes.ToDictionary(n => n.Id);
        var external = new Dictionary<Transform, string>();

        // Script registration order need not match the GameObject. Keep the
        // original order where separately captured components are interleaved.
        foreach (var entry in nodes)
        {
            var node = owners[entry.Value];
            build.Identify?.Invoke(node.Id + ".GameObject", entry.Key.gameObject);
            build.Identify?.Invoke(node.Id + ".Transform", entry.Key);
            bool isRoot = entry.Key == root.transform;
            if (!isRoot && node.MeshId.Length == 0) continue;
            string ComponentKey(Component component)
            {
                if (!component) return null;
                if (ids.TryGetValue(component, out var key)) return key;
                string role = component switch {
                    Transform => "Transform",
                    Animator when isRoot => "Animator",
                    VRC.Core.PipelineManager when isRoot => "PipelineManager",
                    VRCAvatarDescriptor when isRoot => "AvatarDescriptor",
                    MeshFilter when node.MeshId.Length != 0 && node.Deformation == null => "MeshFilter",
                    MeshRenderer when node.MeshId.Length != 0 && node.Deformation == null => "MeshRenderer",
                    SkinnedMeshRenderer when node.Deformation != null => "SkinnedMeshRenderer",
                    _ => null
                };
                if (role != null && component is not Transform)
                    build.Identify?.Invoke(node.Id + "." + role, component);
                return role;
            }
            var keys = entry.Key.GetComponents<Component>().Select(ComponentKey).Where(k => k != null).ToArray();
            if (!isRoot && keys.SequenceEqual(node.Deformation == null
                ? new[] { "Transform", "MeshFilter", "MeshRenderer" }
                : new[] { "Transform", "SkinnedMeshRenderer" })) continue;
            node.AddSnapshot(new ObjectSnapshot("GameObject.components", "GameObject", new[] {
                SnapshotField.Group("m_Component", "vector", keys.Select(key =>
                    SnapshotField.Reference("data", "PPtr<Component>", key)), "PPtr<Component>")
            }));
        }

        // A reference to a prefab asset stays outside the instantiated avatar.
        string Anchor(Transform t)
        {
            if (external.TryGetValue(t, out string key)) return key;
            string parent = t.parent ? Anchor(t.parent) : "";
            key = "AvatarConstraintSource." + external.Count;
            var pose = SerializedObjectCapture.Capture(t, key,
                name => name is "m_LocalRotation" or "m_LocalPosition" or "m_LocalScale");
            owners[nodes[root.transform]].AddSnapshot(new ObjectSnapshot(key, "Transform", pose.Fields.Concat(new[] {
                SnapshotField.Reference("m_Father", "PPtr<Transform>", parent),
                SnapshotField.Scalar("m_Name", "string", t.name),
                SnapshotField.Scalar("m_Layer", "int", t.gameObject.layer),
                SnapshotField.Scalar("m_IsActive", "bool", t.gameObject.activeSelf)
            })));
            external.Add(t, key);
            build.Identify?.Invoke(key + ".GameObject", t.gameObject);
            build.Identify?.Invoke(key + ".Transform", t);
            return key;
        }

        string ExternalSource(Transform source)
        {
            // A transform-only reference frame can be shared as a whole.
            // For models or prefabs containing other components, keep just
            // the referenced node and its ancestors needed for world space.
            var frame = source.root;
            if (!external.ContainsKey(frame) && PrefabUtility.GetPrefabAssetType(frame) == PrefabAssetType.Regular)
            {
                var contents = frame.GetComponentsInChildren<Component>(true);
                if (contents.All(c => c && c.GetType() == typeof(Transform)))
                    foreach (var part in contents) Anchor(part.transform);
            }
            return Anchor(source);
        }

        string Resolve(Object target)
        {
            if (target is Material material) return materialId(material);
            if (target is Mesh mesh) return meshId(mesh);
            if (target is Texture2D image) return textureId(image);
            if (target is RenderTexture surface) return targetId(surface);
            if (target is AudioClip audio) return audioId(audio);
            if (target is RuntimeAnimatorController controller) return controllerId(controller);
            if (target is Component c && ids.TryGetValue(c, out string key)) return key;
            var transform = target switch {
                GameObject obj => obj.transform, Transform t => t, Renderer r => r.transform, _ => null
            };
            return transform && nodes.TryGetValue(transform, out string id) ? id : null;
        }

        foreach (var c in components)
        {
            string Reference(Object target)
            {
                if (c is IConstraint && target is Transform source && EditorUtility.IsPersistent(source))
                    return ExternalSource(source);
                return Resolve(target);
            }
            var owner = owners[nodes[c.transform]];
            if (c is MonoBehaviour script) build.Script(owner, script, ids[c], Reference);
            else build.Native(owner, SerializedObjectCapture.Capture(c, ids[c], IncludeNative, Reference));
        }
        foreach (var group in components.GroupBy(c => c.GetType().Name))
            AvatarCapture.Detail($"ULAC_COMPONENT {group.Key} count={group.Count()}");
        if (external.Count > 0) AvatarCapture.Detail($"ULAC_CONSTRAINT_TRANSFORMS count={external.Count}");
    }
}
