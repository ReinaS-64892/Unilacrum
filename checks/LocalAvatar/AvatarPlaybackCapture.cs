// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Animations;
using UnityEngine;
using Unilacrum;
using Unilacrum.Editor;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using F = Unilacrum.SnapshotField;
using Object = UnityEngine.Object;

// The editor graph can be replaced by SDK preprocessors. Capture the graph
// attached to the processed descriptor and share assets across playable layers.
public sealed partial class AvatarPlaybackCapture
{
    readonly SceneNode root;
    readonly Func<Texture2D, string> texture;
    readonly Func<Material, string> material;
    readonly Dictionary<Object, string> assets = new Dictionary<Object, string>();

    AvatarPlaybackCapture(SceneNode root, Func<Texture2D, string> texture, Func<Material, string> material)
    {
        this.root = root;
        this.texture = texture;
        this.material = material;
    }

    static F Number(string name, int value) => F.Scalar(name, "int", value);
    static F Float(string name, float value) => F.Scalar(name, "float", value);
    static F Text(string name, string value) => F.Scalar(name, "string", value ?? "");
    static F Flag(string name, bool value) => F.Scalar(name, "bool", value);
    static F Items(string name, string element, IEnumerable<F> items) => F.Group(name, "vector", items, element);
    static F Row(string type, params F[] fields) => F.Group("data", type, fields);
    F Ref(string name, string type, Object obj) => F.Reference(name, "PPtr<" + type + ">", Key(obj));

    public static Func<RuntimeAnimatorController, string> Capture(AvatarCapture build, SceneNode root, Animator animator,
        VRCAvatarDescriptor descriptor, IReadOnlyDictionary<Transform, string> nodes,
        Func<Texture2D, string> texture, Func<Material, string> material)
    {
        var capture = new AvatarPlaybackCapture(root, texture, material);
        string Reference(Object target)
        {
            var t = target switch { GameObject go => go.transform, Component c => c.transform, _ => null };
            if (t) return nodes.TryGetValue(t, out var id) ? id : null;
            return capture.Key(target);
        }
        // Capture the whole descriptor. Even disabled settings and arrays
        // without elements are part of the serialized object.
        build.Script(root, descriptor, "AvatarDescriptor", Reference);
        // A station can be the only user of a controller, or share one with the avatar.
        foreach (var station in descriptor.GetComponentsInChildren<VRCStation>(true))
            capture.Key(station.animatorController);
        if (!descriptor.customizeAnimationLayers && !descriptor.customExpressions && !animator.runtimeAnimatorController &&
            capture.assets.Count == 0) return capture.Key;
        root.AddSnapshot(new ObjectSnapshot("AvatarPlayback", "PlayableLayers", new[] {
            capture.Ref("controller", "RuntimeAnimatorController", animator.runtimeAnimatorController)
        }));
        if (build.Identify != null)
            foreach (var pair in capture.assets) build.Identify(pair.Value, pair.Key);
        foreach (var group in capture.assets.Keys.GroupBy(k => k.GetType().Name))
            AvatarCapture.Detail($"ULAC_ANIM {group.Key} count={group.Count()}");
        return capture.Key;
    }

    string Key(Object asset)
    {
        if (!asset) return "";
        if (asset is Texture2D image) return texture(image);
        if (asset is Material value) return material(value);
        if (assets.TryGetValue(asset, out string key)) return key;
        string prefix = asset switch {
            AnimationClip => "AvatarClip", AnimatorController => "AvatarController", AvatarMask => "AvatarMask",
            StateMachineBehaviour => "AvatarBehaviour", VRCExpressionParameters or VRCExpressionsMenu => "AvatarExpressions",
            _ => throw new NotSupportedException($"Unsupported playback asset {asset.GetType().Name}.")
        };
        key = prefix + "." + assets.Count;
        assets.Add(asset, key); // a submenu may refer back to its parent
        ObjectSnapshot data = asset switch {
            AnimationClip clip => Clip(clip, key),
            AnimatorController controller => Controller(controller, key),
            AvatarMask mask => Mask(mask, key),
            _ => SerializedObjectCapture.CaptureScript(asset, key, Key)
        };
        root.AddSnapshot(data);
        return key;
    }

    static ObjectSnapshot Mask(AvatarMask mask, string key) => new ObjectSnapshot(key, "AvatarMask", new[] {
        Text("name", mask.name),
        Items("body", "bool", Enumerable.Range(0, (int)AvatarMaskBodyPart.LastBodyPart)
            .Select(i => Flag("data", mask.GetHumanoidBodyPartActive((AvatarMaskBodyPart)i)))),
        Items("transforms", "TransformMask", Enumerable.Range(0, mask.transformCount).Select(i =>
            Row("TransformMask", Text("path", mask.GetTransformPath(i)), Flag("active", mask.GetTransformActive(i)))))
    });
}
