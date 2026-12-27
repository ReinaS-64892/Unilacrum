// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
#if UNITY_EDITOR && ULAC_VRC_BASE && ULAC_VRC_AVATARS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.AssetImporters;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

namespace Unilacrum.VRChat
{
    // SDK preprocessors can generate objects in memory or create files that
    // disappear at build completion. Only trust dependencies already present
    // on the input avatar. Own everything else needed by the temporary Prefab.
    internal sealed class RebuildSources : IDisposable
    {
        const int MaxControllerObjects = 4096;
        readonly bool keepLoaded;
        readonly HashSet<Object> original;
        readonly Dictionary<Object, Object> copies = new();
        readonly HashSet<Object> owned = new();
        readonly Dictionary<RuntimeAnimatorController, AnimationClip[]> clipTables = new();
        readonly Dictionary<AnimationClip, RebuildClip> swaps = new();

        public RebuildSources(GameObject root, bool keepLoaded)
        {
            this.keepLoaded = keepLoaded;
            original = EditorUtility.CollectDependencies(new Object[] { root })
                .Where(o => o && AssetDatabase.Contains(o)).ToHashSet();
        }

        public Object Capture(Object asset)
        {
            if (asset is RuntimeAnimatorController controller) return Controller(controller);
            // The loaded route only needs the shader from the editor material.
            if (keepLoaded) return asset is Material m ? m.shader : asset;
            return Retain(asset);
        }

        public Object Resolve(Object asset, string slot) =>
            asset && owned.Contains(asset) ? asset : AvatarRebuild.ProjectAsset(asset, slot);

        Object Retain(Object asset)
        {
            if (copies.TryGetValue(asset, out var copy)) return copy;
            if (original.Contains(asset) || asset is not (VRCExpressionsMenu or VRCExpressionParameters or
                Mesh or Material or Texture or Avatar or AvatarMask) || AssetDatabase.GetAssetPath(asset) is
                "Library/unity default resources" or "Resources/unity_builtin_extra") return asset;
            copy = Copy(asset);
            // Cache first. A submenu can link back to an ancestor.
            if (asset is VRCExpressionsMenu or VRCExpressionParameters or Material)
                AvatarRebuild.References(asset, copy, null, (_, value) => Retain(value));
            return copy;
        }

        Object Copy(Object asset)
        {
            Object copy = asset switch
            {
                AnimatorController => new AnimatorController(),
                AnimatorOverrideController => new AnimatorOverrideController(),
                AnimatorStateMachine => new AnimatorStateMachine(),
                AnimatorState => new AnimatorState(),
                AnimatorTransition => new AnimatorTransition(),
                AnimatorStateTransition => new AnimatorStateTransition(),
                BlendTree => new BlendTree(),
                AnimationClip => new AnimationClip(),
                ScriptableObject => ScriptableObject.CreateInstance(asset.GetType()),
                _ => AvatarRebuild.Duplicate(asset)
            };
            owned.Add(copy);
            copies.Add(asset, copy);
            if (asset is ScriptableObject) EditorUtility.CopySerializedManagedFieldsOnly(asset, copy);
            else if (asset is RuntimeAnimatorController or AnimatorStateMachine or AnimatorState or
                AnimatorTransitionBase or Motion) EditorUtility.CopySerialized(asset, copy);
            copy.name = asset.name;
            copy.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return copy;
        }

        static bool HasSwaps(AnimationClip clip) =>
            clip && AnimationUtility.GetObjectReferenceCurveBindings(clip).Length != 0;

        // Freeze the source graph BEFORE copying. Traversing a graph while
        // Unity generates new states or transitions can grow it indefinitely.
        static List<Object> Graph(RuntimeAnimatorController controller, AnimationClip[] clips)
        {
            var nodes = new List<Object>();
            var seen = new HashSet<Object>();
            Object Visit(string _, Object value)
            {
                if (value is (RuntimeAnimatorController or AnimatorStateMachine or AnimatorState or
                    AnimatorTransitionBase or Motion or StateMachineBehaviour or AvatarMask) && seen.Add(value))
                {
                    if (nodes.Count >= MaxControllerObjects)
                        throw new InvalidDataException("Too many objects in the animation controller for a Unity rebuild.");
                    nodes.Add(value);
                }
                return value;
            }
            Visit(null, controller);
            foreach (var clip in clips)
                if (clip) Visit(null, clip);
            for (int i = 0; i < nodes.Count; i++)
                if (nodes[i] is not (AnimationClip or AvatarMask or StateMachineBehaviour))
                    AvatarRebuild.References(nodes[i], null, null, Visit);
            return nodes;
        }

        Object Controller(RuntimeAnimatorController source)
        {
            if (copies.TryGetValue(source, out var existing)) return existing;
            var clips = source.animationClips;
            bool rebind = keepLoaded && clips.Any(HasSwaps);
            if (original.Contains(source) && !rebind) return source;

            var graph = Graph(source, clips);
            var staged = new List<Object>();
            foreach (var node in graph)
            {
                if (copies.ContainsKey(node)) continue;
                if (original.Contains(node) && (node is AvatarMask or StateMachineBehaviour ||
                    node is AnimationClip c && !(keepLoaded && HasSwaps(c)))) continue;
                Copy(node);
                staged.Add(node);
            }
            foreach (var node in staged)
            {
                if (node is AnimationClip clip)
                {
                    var target = (AnimationClip)copies[clip];
                    if (keepLoaded && HasSwaps(clip)) swaps.Add(target, new RebuildClip(clip));
                    else if (!keepLoaded) CopyCurves(clip, target);
                }
                else if (node is not AvatarMask)
                    AvatarRebuild.References(node, copies[node], null, (_, value) => Retain(value));
            }

            var copy = (RuntimeAnimatorController)copies[source];
            // The Writer emits this exact table, including repeated motions.
            // Editor clip names alone are not unique identifiers.
            if (rebind) clipTables.Add(copy, clips.Select(c =>
                c && copies.TryGetValue(c, out var item) ? (AnimationClip)item : c).ToArray());
            return copy;
        }

        void CopyCurves(AnimationClip source, AnimationClip target)
        {
            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(source))
            {
                var keys = AnimationUtility.GetObjectReferenceCurve(source, binding);
                for (int i = 0; i < keys.Length; i++)
                    if (keys[i].value) keys[i].value = Retain(keys[i].value);
                AnimationUtility.SetObjectReferenceCurve(target, binding, keys);
            }
        }

        public Object BindController(RuntimeAnimatorController loaded, RuntimeAnimatorController source,
            string slot, LoadedAvatarAssets assets)
        {
            Resolve(source, slot);
            if (!clipTables.TryGetValue(source, out var captured)) return source;
            var clips = loaded.animationClips;
            if (captured.Length != clips.Length)
                throw new InvalidDataException("Controller clip count changed before the Unity rebuild.");
            for (int i = 0; i < clips.Length; i++)
            {
                if (!captured[i] && !clips[i]) continue;
                if (!captured[i] || !clips[i] || captured[i].name != clips[i].name)
                    throw new InvalidDataException("Controller clip order changed before the Unity rebuild.");
                if (swaps.TryGetValue(captured[i], out var swap)) swap.Bind(clips[i], captured[i], assets);
            }
            return source;
        }

        public void Attach(AssetImportContext context)
        {
            int index = 0;
            foreach (var item in owned)
            {
                if (!item) throw new InvalidDataException("Lost a generated asset before the Unity rebuild.");
                item.hideFlags = HideFlags.None;
                context.AddObjectToAsset("source" + index++, item);
            }
        }

        public void Dispose()
        {
            foreach (var item in owned)
                if (item && !EditorUtility.IsPersistent(item)) Object.DestroyImmediate(item);
            owned.Clear();
            copies.Clear();
        }
    }
}
#endif
