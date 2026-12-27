// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
#if UNITY_EDITOR && ULAC_VRC_BASE && ULAC_VRC_AVATARS
using System.Collections.Generic;
using System.IO;
using UnityEditor;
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
        readonly Dictionary<Object, Object> copies = new();
        readonly AssetImportContext context;
        readonly Transform root;
        readonly RebuildSources sources;

        public LoadedAvatarAssets(AssetImportContext context, Transform root, RebuildSources sources)
        {
            this.context = context;
            this.root = root;
            this.sources = sources;
        }

        Object Copy(Object asset)
        {
            Object copy;
            if (asset is ScriptableObject)
            {
                copy = ScriptableObject.CreateInstance(asset.GetType());
                EditorUtility.CopySerializedManagedFieldsOnly(asset, copy);
            }
            else copy = AvatarRebuild.Duplicate(asset);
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
            if (asset is Material material)
            {
                int queue = material.rawRenderQueue;
                var copy = (Material)Copy(asset);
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
                // Switching back to the compilable shader can clear an
                // explicit queue. Preserve -1 for materials using its default.
                if (copy.rawRenderQueue != queue) copy.renderQueue = queue;
                if (copy.rawRenderQueue != queue)
                    throw new InvalidDataException("再ビルド用 Material.rawRenderQueue を保持できません。");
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
            if (asset is RuntimeAnimatorController controller)
                return copies[asset] = sources.BindController(controller, (RuntimeAnimatorController)source, slot, this);
            return AvatarRebuild.ProjectAsset(source, slot);
        }
    }
}
#endif
