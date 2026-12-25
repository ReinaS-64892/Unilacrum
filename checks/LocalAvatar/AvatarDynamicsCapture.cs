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
        AudioSource or VRCSpatialAudioSource or VRCStation or Rigidbody or SpringJoint or BoxCollider or
        VRCPhysBone or VRCPhysBoneCollider or VRCContactSender or VRCContactReceiver or VRCHeadChop or
        VRCPositionConstraint or VRCRotationConstraint or VRCScaleConstraint or VRCParentConstraint or
        VRCAimConstraint or VRCLookAtConstraint or ParticleSystem or ParticleSystemRenderer or
        PositionConstraint or RotationConstraint or ScaleConstraint or ParentConstraint or AimConstraint or LookAtConstraint;

    static bool Include(string name) =>
        name is not ("m_ObjectHideFlags" or "m_CorrespondingSourceObject" or "m_PrefabInstance" or
            "m_PrefabAsset" or "m_GameObject" or "m_EditorHideFlags" or "m_Script" or "m_Name" or
            "m_EditorClassIdentifier" or "showGizmos" or "boneOpacity" or "limitOpacity" or
            "m_ScaleInLightmap" or "m_ReceiveGI" or "m_PreserveUVs" or "m_IgnoreNormalsForChartDetection" or
            "m_ImportantGI" or "m_StitchLightmapSeams" or "m_SelectedEditorRenderState" or "m_MinimumChartSize" or
            "m_AutoUVMaxDistance" or "m_AutoUVMaxAngle" or "m_LightmapParameters" or "m_IsLocked") &&
        !name.StartsWith("foldout_", StringComparison.Ordinal);

    public static void Capture(SceneDocument doc, GameObject root, IReadOnlyDictionary<Transform, string> nodes,
        Func<Material, string> materialId, Func<Mesh, string> meshId, Func<Texture2D, string> textureId,
        Func<AudioClip, string> audioId, Func<RuntimeAnimatorController, string> controllerId)
    {
        // Register all components before capturing any references. Bones and
        // colliders may refer to each other or share the same GameObject.
        var components = root.GetComponentsInChildren<Component>(true).Where(Supported).ToArray();
        var ids = components.Select((c, i) => (c, key: "AvatarComponent." + i)).ToDictionary(x => x.c, x => x.key);
        var owners = doc.Nodes.ToDictionary(n => n.Id);

        string Resolve(Object target)
        {
            if (target is Material material) return materialId(material);
            if (target is Mesh mesh) return meshId(mesh);
            if (target is Texture2D image) return textureId(image);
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
                {
                    var matches = nodes.Where(n => PrefabUtility.GetCorrespondingObjectFromSource(n.Key) == source)
                        .Take(2).ToArray();
                    if (matches.Length == 1) return matches[0].Value;
                    Debug.LogWarning($"ULAC_EXTERNAL_SOURCE {c.GetType().Name} matches={matches.Length}, writing null");
                    return "";
                }
                return Resolve(target);
            }
            owners[nodes[c.transform]].AddSnapshot(SerializedObjectCapture.Capture(c, ids[c], Include, Reference));
        }
        foreach (var group in components.GroupBy(c => c.GetType().Name))
            Debug.Log($"ULAC_COMPONENT {group.Key} count={group.Count()}");
    }
}
