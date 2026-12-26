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
    // All copies belong to the one temporary Prefab. Keep shared references
    // shared, including material swaps in clips and icons on expression menus.
    internal sealed class LoadedAvatarAssets
    {
        const int MaxControllerObjects = 4096;
        readonly Dictionary<Object, Object> copies = new();
        readonly AssetImportContext context;
        readonly Transform root;

        public LoadedAvatarAssets(AssetImportContext context, Transform root)
        {
            this.context = context;
            this.root = root;
        }

        Object Copy(Object asset)
        {
            Object copy;
            if (asset is ScriptableObject)
            {
                copy = ScriptableObject.CreateInstance(asset.GetType());
                EditorUtility.CopySerializedManagedFieldsOnly(asset, copy);
            }
            else copy = Object.Instantiate(asset);
            copy.name = asset.name;
            copies.Add(asset, copy);
            context.AddObjectToAsset("dependency" + copies.Count, copy);
            return copy;
        }

        public Object Bind(Object asset, Object source, string slot)
        {
            if (copies.TryGetValue(asset, out var existing)) return existing;
            // Built-in resources are already shared with the player.
            if (asset is Mesh or Texture && AssetDatabase.GetAssetPath(asset) is
                "Library/unity default resources" or "Resources/unity_builtin_extra") return asset;
            if (asset is Mesh or Texture or Avatar or AvatarMask) return Copy(asset);
            if (asset is Material)
            {
                var copy = Copy(asset);
                AvatarRebuild.References(asset, copy, root, (key, value) =>
                {
                    if (value is Texture) return Bind(value, null, key);
                    if (value is Shader shader)
                    {
                        // Player shader programs lack the source Unity needs
                        // to compile. Use the shader selected during capture.
                        if (shader.name == "Unilacrum/AvatarParticles" && (!source || source.name != shader.name))
                            source = AssetDatabase.LoadAssetAtPath<Shader>(
                                "Packages/io.github.reinas-64892.unilacrum.unity/Editor/VRChat/AvatarParticles.shader");
                        if (source is Shader original && original && original.name == shader.name)
                            return AvatarRebuild.ProjectAsset(original, key);
                    }
                    throw new InvalidDataException("Cannot rebind the loaded material dependency " + key);
                });
                return copy;
            }
            if (asset is VRCExpressionsMenu or VRCExpressionParameters)
            {
                var copy = Copy(asset);
                AvatarRebuild.References(asset, copy, root, (key, value) =>
                {
                    if (value is MonoScript) return value;
                    if (value is Texture) return Bind(value, null, key);
                    if (value is VRCExpressionsMenu) return Bind(value, source, key);
                    throw new InvalidDataException("Unknown expression asset reference " + key);
                });
                return copy;
            }
            source = AvatarRebuild.ProjectAsset(source, slot);
            if (asset is RuntimeAnimatorController loaded)
                return Controller(loaded, (RuntimeAnimatorController)source);
            return source;
        }

        // A player AnimatorController lacks the authoring state machine. Use
        // that graph from the project, rebinding graphics in the same clip
        // reference slots to the loaded objects before compiling it again.
        Object Controller(RuntimeAnimatorController loaded, RuntimeAnimatorController source)
        {
            const string mapping = "m_ClipBindingConstant.pptrCurveMapping";
            var replacements = new Dictionary<Object, Object>();
            var clips = new HashSet<AnimationClip>();
            var originals = source.animationClips.Where(c => c).Distinct().ToLookup(c => c.name);
            foreach (var clip in loaded.animationClips.Where(c => c).Distinct())
            {
                using var data = new SerializedObject(clip);
                using var values = data.FindProperty(mapping);
                if (values == null || values.arraySize == 0) continue;
                var matches = originals[clip.name];
                if (matches.Count() != 1)
                    throw new InvalidDataException("材質などを参照するアニメーションクリップの原本を一意に特定できません。");
                var original = matches.Single();
                using var project = new SerializedObject(original);
                using var refs = project.FindProperty(mapping);
                if (refs == null || refs.arraySize != values.arraySize)
                    throw new InvalidDataException("Animation reference count changed before the rebuild.");
                for (int i = 0; i < values.arraySize; i++)
                {
                    using var player = values.GetArrayElementAtIndex(i);
                    if (player.objectReferenceValue is not (Mesh or Material or Texture)) continue;
                    using var editor = refs.GetArrayElementAtIndex(i);
                    Object key = editor.objectReferenceValue;
                    var value = player.objectReferenceValue;
                    if (!key || key.GetType() != value.GetType() || key.name != value.name)
                        throw new InvalidDataException("Animation reference changed before the rebuild.");
                    var copy = Bind(value, (key as Material)?.shader, mapping);
                    if (replacements.TryGetValue(key, out var other) && other != copy)
                        throw new InvalidDataException("Ambiguous animation reference.");
                    replacements[key] = copy;
                    clips.Add(original);
                }
            }
            if (replacements.Count == 0) return source;

            // Freeze the finite set of authoring objects before making *any*
            // controller copies. Unity can create new transitions and states
            // while copying. Never enqueue references found on those copies.
            var paths = new HashSet<string> { AssetDatabase.GetAssetPath(source) };
            if (source is AnimatorOverrideController overrides)
                paths.Add(AssetDatabase.GetAssetPath(overrides.runtimeAnimatorController));
            var graph = paths.SelectMany(AssetDatabase.LoadAllAssetsAtPath)
                .Where(o => o is RuntimeAnimatorController or AnimatorStateMachine or AnimatorState or
                    AnimatorTransitionBase or BlendTree).Concat(clips).Distinct().ToArray();
            if (!graph.Contains(source) || graph.Length > MaxControllerObjects)
                throw new InvalidDataException("Cannot stage the animation controller within the rebuild limit.");

            var staged = new Dictionary<Object, Object>();
            foreach (var node in graph)
            {
                if (copies.ContainsKey(node)) continue;
                Object copy = node switch
                {
                    AnimatorController => new AnimatorController(),
                    AnimatorOverrideController => new AnimatorOverrideController(),
                    AnimatorStateMachine => new AnimatorStateMachine(),
                    AnimatorState => new AnimatorState(),
                    AnimatorTransition => new AnimatorTransition(),
                    AnimatorStateTransition => new AnimatorStateTransition(),
                    BlendTree => new BlendTree(),
                    AnimationClip => new AnimationClip(),
                    _ => throw new InvalidDataException("Unsupported animation graph object.")
                };
                EditorUtility.CopySerialized(node, copy);
                copies.Add(node, copy);
                context.AddObjectToAsset("dependency" + copies.Count, copy);
                staged.Add(node, copy);
            }

            foreach (var pair in staged)
            {
                // Unity regenerates the player mapping from the editor curves.
                if (pair.Key is AnimationClip clip)
                {
                    foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    {
                        var frames = AnimationUtility.GetObjectReferenceCurve(clip, binding);
                        for (int i = 0; i < frames.Length; i++)
                            if (frames[i].value && replacements.TryGetValue(frames[i].value, out var asset))
                                frames[i].value = asset;
                        AnimationUtility.SetObjectReferenceCurve((AnimationClip)pair.Value, binding, frames);
                    }
                    continue;
                }
                AvatarRebuild.References(pair.Key, pair.Value, root, (key, value) =>
                    replacements.TryGetValue(value, out var replacement) || copies.TryGetValue(value, out replacement)
                        ? replacement : value);
            }
            return copies[loaded] = copies[source];
        }
    }
}
#endif
