// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
#if UNITY_EDITOR && ULAC_VRC_BASE && ULAC_VRC_AVATARS
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Unilacrum.VRChat
{
    // The SDK may free both an editor clip and its animated materials. Store
    // their reference slots while they are alive, not the material instances.
    internal sealed class RebuildClip
    {
        const string Mapping = "m_ClipBindingConstant.pptrCurveMapping";
        readonly (string name, Shader shader, int first)[] materials;
        readonly List<(EditorCurveBinding binding, ObjectReferenceKeyframe[] frames, int[] slots)> curves = new();
        AnimationClip bound;

        public RebuildClip(AnimationClip source)
        {
            using var data = new SerializedObject(source);
            using var refs = data.FindProperty(Mapping);
            if (refs == null) throw new InvalidDataException("Missing animation reference table.");
            materials = new (string, Shader, int)[refs.arraySize];
            var indices = new Dictionary<Material, int>();
            for (int i = 0; i < refs.arraySize; i++)
            {
                using var entry = refs.GetArrayElementAtIndex(i);
                if (!entry.objectReferenceValue) continue;
                if (entry.objectReferenceValue is not Material material)
                    throw new InvalidDataException("Expected an animated material.");
                indices.TryAdd(material, i);
                materials[i] = (material.name, material.shader, indices[material]);
            }
            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(source))
            {
                var frames = AnimationUtility.GetObjectReferenceCurve(source, binding);
                var slots = new int[frames.Length];
                for (int i = 0; i < frames.Length; i++)
                {
                    slots[i] = -1;
                    if (!frames[i].value) continue;
                    if (frames[i].value is not Material m || !indices.TryGetValue(m, out slots[i]))
                        throw new InvalidDataException("Missing animated material reference.");
                    frames[i].value = null;
                }
                curves.Add((binding, frames, slots));
            }
        }

        public void Bind(AnimationClip loaded, AnimationClip target, LoadedAvatarAssets assets)
        {
            if (bound == loaded) return;
            if (bound) throw new InvalidDataException("Ambiguous shared animation clip.");
            using var data = new SerializedObject(loaded);
            using var refs = data.FindProperty(Mapping);
            if (refs == null || refs.arraySize != materials.Length)
                throw new InvalidDataException("Animation reference count changed before the Unity rebuild.");
            var replacements = new Material[materials.Length];
            for (int i = 0; i < materials.Length; i++)
            {
                using var entry = refs.GetArrayElementAtIndex(i);
                var (name, shader, first) = materials[i];
                if (!entry.objectReferenceValue && name == null) continue;
                if (entry.objectReferenceValue is not Material m || m.name != name)
                    throw new InvalidDataException("Animation reference changed before the Unity rebuild.");
                replacements[i] = (Material)assets.Bind(m, shader, Mapping);
                if (replacements[first] != replacements[i])
                    throw new InvalidDataException("A shared animated material changed before the Unity rebuild.");
            }
            foreach (var (binding, frames, slots) in curves)
            {
                for (int i = 0; i < slots.Length; i++)
                    if (slots[i] >= 0) frames[i].value = replacements[slots[i]];
                AnimationUtility.SetObjectReferenceCurve(target, binding, frames);
            }
            bound = loaded;
        }
    }
}
#endif
