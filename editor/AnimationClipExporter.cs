// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using Unilacrum.Unity;

namespace Unilacrum.Editor
{
    /// <summary>Rebuilds an editable clip from the scalar bindings exposed by the Editor.</summary>
    public static class AnimationClipExporter
    {
        private static readonly Type[] Components =
        {
            typeof(Transform), typeof(GameObject), typeof(Animator), typeof(MeshRenderer),
            typeof(SkinnedMeshRenderer), typeof(Light), typeof(Camera), typeof(PositionConstraint),
            typeof(RotationConstraint), typeof(ScaleConstraint), typeof(AimConstraint),
            typeof(ParentConstraint), typeof(LookAtConstraint)
        };

        /// <summary>The caller owns the resulting clip and can save it with AssetDatabase.CreateAsset.</summary>
        public static AnimationClip Create(SceneAnimation source,
            Func<ResourceReference, UnityEngine.Object> resolveResource = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (source.AdditiveReference?.UsesPreview == true)
                throw new InvalidOperationException("Use CreateAll to retain the external reference clip.");
            return Build(source, null, resolveResource);
        }

        /// <summary>Returns caller-owned clips and their distinct external reference clips.</summary>
        public static AnimationClip[] CreateAll(IEnumerable<SceneAnimation> sources, out AnimationClip[] previews,
            Func<ResourceReference, UnityEngine.Object> resolveResource = null)
        {
            var references = new Dictionary<SceneAnimation, AnimationClip>();
            var clips = new List<AnimationClip>();
            try
            {
                foreach (var source in sources)
                {
                    AnimationClip preview = null;
                    if (source.AdditiveReference is { UsesPreview: true } reference &&
                        !references.TryGetValue(reference.Source, out preview))
                    {
                        preview = Build(reference.Source, null, resolveResource);
                        references.Add(reference.Source, preview);
                    }
                    clips.Add(Build(source, preview, resolveResource));
                }
                previews = references.Values.ToArray();
                return clips.ToArray();
            }
            catch
            {
                foreach (var clip in clips) UnityEngine.Object.DestroyImmediate(clip);
                foreach (var preview in references.Values) UnityEngine.Object.DestroyImmediate(preview);
                throw;
            }
        }

        private static AnimationClip Build(SceneAnimation source, AnimationClip preview,
            Func<ResourceReference, UnityEngine.Object> resolveResource)
        {
            var entries = source.ImportedCurves;
            if (!source.HasImportedCurves)
            {
                // Pose imports retain only the root Animator bindings, including masked omissions.
                if (source.HumanMotion?.SourceCurves is not { Count: > 0 } channels)
                    throw new InvalidDataException("Expected imported Editor curves or Humanoid source curves.");
                entries = channels.Select(c => new BoundCurve("", typeof(Animator).FullName, c)).ToArray();
            }
            var bindings = new EditorCurveBinding[entries.Count];
            var curves = new AnimationCurve[bindings.Length];
            for (int i = 0; i < curves.Length; i++)
            {
                var entry = entries[i];
                var type = Array.Find(Components, t => t.FullName == entry.ComponentType);
                if (type == null) throw new NotSupportedException("Unknown animation component " + entry.ComponentType);
                bindings[i] = entry.Discrete
                    ? EditorCurveBinding.DiscreteCurve(entry.Path, type, entry.Curve.Name)
                    : EditorCurveBinding.FloatCurve(entry.Path, type, entry.Curve.Name);
                var curve = curves[i] = UnityScene.CreateAnimatorCurve(entry.Curve);
                for (int j = 0; j < entry.Curve.Keys.Count; j++)
                {
                    var key = entry.Curve.Keys[j];
                    int mode = key.TangentMode;
                    if (mode == 0) continue;
                    var left = (AnimationUtility.TangentMode)((mode >> 1) & 255);
                    var right = (AnimationUtility.TangentMode)((mode >> 9) & 255);
                    if (!Enum.IsDefined(typeof(AnimationUtility.TangentMode), left) ||
                        !Enum.IsDefined(typeof(AnimationUtility.TangentMode), right))
                        throw new InvalidDataException("Unknown tangent mode.");
                    AnimationUtility.SetKeyBroken(curve, j, (mode & 1) != 0);
                    AnimationUtility.SetKeyLeftTangentMode(curve, j, left);
                    AnimationUtility.SetKeyRightTangentMode(curve, j, right);
                }
                // Setting tangent modes may recalculate neighboring slopes.
                var keys = curve.keys;
                for (int j = 0; j < keys.Length; j++)
                {
                    var key = entry.Curve.Keys[j];
                    keys[j].inTangent = key.InSlope;
                    keys[j].outTangent = key.OutSlope;
                    keys[j].weightedMode = (WeightedMode)key.Weights;
                    keys[j].inWeight = key.InWeight;
                    keys[j].outWeight = key.OutWeight;
                }
                curve.keys = keys;
            }
            var events = UnityScene.CreateAnimationEvents(source, resolveResource);
            var clip = new AnimationClip
            {
                name = source.Name, frameRate = (float)source.FrameRate,
                legacy = source.Legacy, wrapMode = (WrapMode)source.WrapMode
            };
            try
            {
                AnimationUtility.SetEditorCurves(clip, bindings, curves);
                AnimationUtility.SetAnimationEvents(clip, events);
                var settings = AnimationUtility.GetAnimationClipSettings(clip);
                settings.loopTime = source.LoopTime;
                settings.loopBlend = source.LoopPose;
                settings.cycleOffset = source.CycleOffset;
                var root = source.RootSettings;
                settings.loopBlendOrientation = root.LockRootRotation;
                settings.loopBlendPositionY = root.LockRootHeightY;
                settings.loopBlendPositionXZ = root.LockRootPositionXZ;
                settings.keepOriginalOrientation = root.KeepOriginalOrientation;
                settings.keepOriginalPositionY = root.KeepOriginalPositionY;
                settings.keepOriginalPositionXZ = root.KeepOriginalPositionXZ;
                settings.orientationOffsetY = root.RotationOffset;
                settings.level = root.HeightOffset;
                settings.mirror = root.Mirror;
                settings.heightFromFeet = root.HeightFromFeet;
                settings.stopTime = (float)source.Duration;
                if (source.AdditiveReference is { } reference)
                {
                    settings.hasAdditiveReferencePose = true;
                    settings.additiveReferencePoseClip = preview ? preview : clip;
                    settings.additiveReferencePoseTime = (float)reference.Time;
                }
                AnimationUtility.SetAnimationClipSettings(clip, settings);
                var center = source.LocalBounds.Center;
                var extents = source.LocalBounds.Extents;
                clip.localBounds = new Bounds(new Vector3(center.X, center.Y, center.Z),
                    2 * new Vector3(extents.X, extents.Y, extents.Z));
                return clip;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(clip);
                throw;
            }
        }
    }
}
