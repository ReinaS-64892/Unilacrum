// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Google.Protobuf.Collections;

namespace Unilacrum
{
    public sealed class SceneLegacyPlayer
    {
        public IReadOnlyList<int> Clips { get; }
        public bool BasedOnRenderers { get; }

        public SceneLegacyPlayer(IEnumerable<int> clips, bool basedOnRenderers)
        {
            Clips = Array.AsReadOnly(clips.ToArray());
            BasedOnRenderers = basedOnRenderers;
        }
    }

    public sealed partial class SceneNode
    {
        public SceneLegacyPlayer? LegacyPlayer
        {
            get => Data.LegacyPlayer is { } p ? new SceneLegacyPlayer(p.Clips, p.BasedOnRenderers) : null;
            set => Data.LegacyPlayer = value == null ? null : new Wire.LegacyPlayer
                { Clips = { value.Clips }, BasedOnRenderers = value.BasedOnRenderers };
        }
    }

    public enum ClipWrap { Default = 0, Once = 1, Loop = 2, PingPong = 4, ClampForever = 8 }

    public readonly struct SceneTransformSample
    {
        public Vector3 Position { get; }
        public Quaternion Rotation { get; }
        public Vector3 Scale { get; }

        public SceneTransformSample(Vector3 position, Quaternion rotation, Vector3 scale)
        {
            Position = position;
            Rotation = rotation;
            Scale = scale;
        }
    }

    public sealed class TransformTrack
    {
        public string NodeId { get; }
        public IReadOnlyList<SceneTransformSample> Samples { get; }

        public TransformTrack(string nodeId, IEnumerable<SceneTransformSample> samples)
        {
            NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            Samples = Array.AsReadOnly(samples.ToArray());
        }
    }

    /// <summary>Model-space Animator curves derived from a source node, separate from its local pose.</summary>
    public sealed class SceneMotion
    {
        public string RootId { get; }
        public TransformTrack? Root { get; }
        public TransformTrack? Node { get; }

        internal IEnumerable<TransformTrack> Tracks
        {
            get
            {
                if (Root != null) yield return Root;
                if (Node != null) yield return Node;
            }
        }

        public SceneMotion(string rootId, TransformTrack? root, TransformTrack? node)
        {
            if (string.IsNullOrWhiteSpace(rootId)) throw new InvalidDataException("Missing motion root.");
            RootId = rootId;
            if (root == null && node == null) throw new InvalidDataException("Missing motion tracks.");
            Root = root;
            Node = node;
        }
    }

    public sealed class BlendShapeTrack
    {
        public string NodeId { get; }
        public string ShapeName { get; }
        /// <summary>Source channel ordinal among equal names, including unkeyed channels.</summary>
        public int NameOccurrence { get; }
        public IReadOnlyList<float> Samples { get; }

        public BlendShapeTrack(string nodeId, string shapeName, IEnumerable<float> samples)
            : this(nodeId, shapeName, 0, samples) { }

        public BlendShapeTrack(string nodeId, string shapeName, int nameOccurrence, IEnumerable<float> samples)
        {
            NameOccurrence = nameOccurrence;
            NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            ShapeName = shapeName ?? throw new ArgumentNullException(nameof(shapeName));
            Samples = Array.AsReadOnly(samples.ToArray());
        }
    }

    public sealed class VisibilityTrack
    {
        public string NodeId { get; }
        public IReadOnlyList<float> Samples { get; }

        public VisibilityTrack(string nodeId, IEnumerable<float> samples)
        {
            NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            Samples = Array.AsReadOnly(samples.ToArray());
        }
    }

    // Stable wire IDs, also shared with the native FBX bridge.
    public enum AnimatedProperty
    {
        LightIntensity = 1, LightRed = 2, LightGreen = 3, LightBlue = 4, LightSpotAngle = 5, LightRange = 6,
        CameraFocalLength = 7, CameraFocusDistance = 8, CameraSensorWidth = 9, CameraSensorHeight = 10,
        CameraShiftX = 11, CameraShiftY = 12, CameraNearClipCurve = 13, CameraFarClipCurve = 14,
        CameraFieldOfView = 15, CameraOrthographicSize = 16, LookAtRoll = 17,
        ConstraintWeight = 18, ConstraintSourceWeight = 19,
        TranslationOffsetX = 20, TranslationOffsetY, TranslationOffsetZ,
        RotationOffsetX = 23, RotationOffsetY, RotationOffsetZ,
        ScaleOffsetX = 26, ScaleOffsetY, ScaleOffsetZ,
        AimVectorX = 29, AimVectorY, AimVectorZ,
        UpVectorX = 32, UpVectorY, UpVectorZ,
        WorldUpVectorX = 35, WorldUpVectorY, WorldUpVectorZ,
        MaterialRed = 38, MaterialGreen, MaterialBlue, MaterialAlpha,
        EmissionRed = 42, EmissionGreen, EmissionBlue
    }

    public sealed class PropertyTrack
    {
        public string NodeId { get; }
        public AnimatedProperty Property { get; }
        public IReadOnlyList<float> Samples { get; }
        public IReadOnlyList<int> Frames { get; }
        public IReadOnlyList<float> Slopes { get; }
        public int ConstraintIndex { get; }
        public int SourceIndex { get; }
        public int MaterialSlot { get; }
        public bool TargetsLight => Property <= AnimatedProperty.LightRange;

        public PropertyTrack(string nodeId, AnimatedProperty property, IEnumerable<float> samples)
            : this(nodeId, property, samples, Array.Empty<int>(), Array.Empty<float>()) { }

        public PropertyTrack(string nodeId, AnimatedProperty property, IEnumerable<float> samples,
            IEnumerable<int> frames, IEnumerable<float> slopes, int constraintIndex = -1, int sourceIndex = -1, int materialSlot = -1)
        {
            if (constraintIndex < -1 || sourceIndex < -1 ||
                (constraintIndex >= 0) != (property is >= AnimatedProperty.ConstraintWeight and <= AnimatedProperty.WorldUpVectorZ) ||
                (sourceIndex >= 0 && (constraintIndex < 0 || property == AnimatedProperty.ConstraintWeight)) ||
                (property == AnimatedProperty.ConstraintSourceWeight && sourceIndex < 0))
                throw new InvalidDataException("Invalid constraint animation indices.");
            if (materialSlot < -1 || (materialSlot >= 0) != (property is >= AnimatedProperty.MaterialRed and <= AnimatedProperty.EmissionBlue))
                throw new InvalidDataException("Invalid material animation slot.");
            MaterialSlot = materialSlot;
            ConstraintIndex = constraintIndex;
            SourceIndex = sourceIndex;
            NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            if (!Enum.IsDefined(typeof(AnimatedProperty), property))
                throw new InvalidDataException("Unknown animation property.");
            Property = property;
            Frames = Array.AsReadOnly(frames.ToArray());
            Slopes = Array.AsReadOnly(slopes.ToArray());
            Samples = Array.AsReadOnly(samples.ToArray());
        }

        internal bool HasTarget(SceneNode node)
        {
            if (MaterialSlot >= 0) return node.MeshId.Length != 0 && MaterialSlot < node.MaterialIds.Count;
            if (ConstraintIndex < 0)
                return Property == AnimatedProperty.LookAtRoll ? node.LookAt != null :
                    TargetsLight ? node.Light != null : node.Camera != null;
            if (ConstraintIndex >= node.Constraints.Count) return false;
            var constraint = node.Constraints[ConstraintIndex];
            if (SourceIndex >= constraint.Sources.Count) return false;
            if (Property <= AnimatedProperty.ConstraintSourceWeight) return true;
            if ((SourceIndex >= 0) != (constraint.Kind == ConstraintKind.Parent)) return false;
            return Property switch
            {
                <= AnimatedProperty.TranslationOffsetZ => constraint.Kind is ConstraintKind.Position or ConstraintKind.Parent,
                <= AnimatedProperty.RotationOffsetZ => constraint.Kind is ConstraintKind.Rotation or ConstraintKind.Parent or ConstraintKind.Aim,
                <= AnimatedProperty.ScaleOffsetZ => constraint.Kind == ConstraintKind.Scale,
                _ => constraint.Kind == ConstraintKind.Aim
            };
        }

        internal bool ValidGrid(int count)
        {
            if (Frames.Count == 0) return Samples.Count == count && Slopes.Count == 0;
            if (Frames.Count != Samples.Count || Frames.Count != Slopes.Count || !Slopes.All(float.IsFinite) ||
                Frames[0] != 0 || Frames[Frames.Count - 1] != count - 1) return false;
            for (int i = 1; i < Frames.Count; i++)
                if (Frames[i] <= Frames[i - 1]) return false;
            return true;
        }

        public static double Hermite(double a, double b, double slopeA, double slopeB, double seconds, double t)
        {
            double u = 1 - t;
            return u * u * ((1 + 2 * t) * a + t * seconds * slopeA) +
                t * t * ((1 + 2 * u) * b - u * seconds * slopeB);
        }
    }

    /// <summary>Data only. Sampling a pose never invokes a receiver.</summary>
    public sealed class SceneAnimationEvent
    {
        public double Time { get; }
        public string FunctionName { get; }
        public string StringParameter { get; }
        public float FloatParameter { get; }
        public int IntParameter { get; }
        public bool DontRequireReceiver { get; }
        public ResourceReference? ObjectParameter { get; }

        public SceneAnimationEvent(double time, string functionName, string stringParameter = "",
            float floatParameter = 0, int intParameter = 0, bool dontRequireReceiver = false,
            long objectFileId = 0, string? objectGuid = null, int objectType = 3)
        {
            if (!double.IsFinite(time) || Math.Abs(time) > float.MaxValue || !float.IsFinite(floatParameter) ||
                objectType < 0 || (objectFileId == 0 && objectGuid != null))
                throw new InvalidDataException("Invalid animation event.");
            Time = time;
            FunctionName = functionName ?? throw new ArgumentNullException(nameof(functionName));
            StringParameter = stringParameter ?? throw new ArgumentNullException(nameof(stringParameter));
            FloatParameter = floatParameter;
            IntParameter = intParameter;
            DontRequireReceiver = dontRequireReceiver;
            if (objectFileId != 0)
                ObjectParameter = new ResourceReference(ComponentValue.Reference(objectFileId, objectGuid, objectType));
        }

        internal Wire.Animation.Types.Event ToWire() => new Wire.Animation.Types.Event
        {
            Time = Time, FunctionName = FunctionName, StringParameter = StringParameter,
            FloatParameter = FloatParameter, IntParameter = IntParameter, DontRequireReceiver = DontRequireReceiver,
            ObjectFileId = ObjectParameter?.FileId ?? 0, ObjectGuid = ObjectParameter?.Guid ?? "",
            ObjectType = ObjectParameter?.Type ?? 0
        };
    }

    public sealed class SceneAnimation
    {
        private const int TransformWidth = 10;

        public string Name { get; }
        public double StartTime { get; }
        public double Duration { get; }
        public double FrameRate { get; }
        public IReadOnlyList<TransformTrack> Transforms { get; }
        public IReadOnlyList<BlendShapeTrack> BlendShapes { get; }
        /// <summary>One track per renderer and shape name, applied to the first matching channel by Unity.</summary>
        public IReadOnlyList<BlendShapeTrack> EffectiveBlendShapes { get; }
        public IReadOnlyList<VisibilityTrack> Visibility { get; }
        public IReadOnlyList<PropertyTrack> Properties { get; }
        public int SampleCount { get; }
        public string TakeName { get; }
        public bool LoopTime { get; }
        public bool LoopPose { get; }
        public float CycleOffset { get; }
        public IReadOnlyList<SceneAnimationEvent> Events { get; }
        public SceneAnimationMask? Mask { get; }
        public IReadOnlyList<AnimatorCurve> AnimatorCurves { get; }
        public SceneMotion? Motion { get; }
        public RootMotionSettings RootSettings { get; }
        public AdditiveReferencePose? AdditiveReference { get; private set; }

        /// <summary>Returns a clip sharing the original tracks, with an absolute source reference frame.</summary>
        public SceneAnimation WithAdditiveReference(double frame, SceneAnimation? preview = null)
        {
            var copy = (SceneAnimation)MemberwiseClone();
            copy.AdditiveReference = new AdditiveReferencePose(frame, copy, preview);
            return copy;
        }

        /// <summary>Optional Editor bindings, independent of the sampled playback tracks.</summary>
        public IReadOnlyList<BoundCurve> ImportedCurves { get; private set; } = Array.Empty<BoundCurve>();

        public bool HasImportedCurves { get; private set; }
        public bool Legacy { get; private set; }
        public ClipWrap WrapMode { get; private set; }

        public SceneBounds LocalBounds { get; private set; }
        private bool HasBounds => LocalBounds.Center != Vector3.Zero || LocalBounds.Extents != Vector3.Zero;

        public SceneAnimation WithPlayback(bool legacy, ClipWrap wrapMode) => WithPlayback(legacy, wrapMode, LocalBounds);

        public SceneAnimation WithPlayback(bool legacy, ClipWrap wrapMode, SceneBounds localBounds)
        {
            if (!Enum.IsDefined(typeof(ClipWrap), wrapMode)) throw new InvalidDataException("Invalid clip wrap mode.");
            var copy = (SceneAnimation)MemberwiseClone();
            copy.Legacy = legacy;
            copy.WrapMode = wrapMode;
            copy.LocalBounds = localBounds;
            if (AdditiveReference is { UsesPreview: false } reference)
                copy.AdditiveReference = new AdditiveReferencePose(reference.Frame, copy, null);
            return copy;
        }

        public SceneAnimation WithImportedCurves(IEnumerable<BoundCurve> curves)
        {
            var copy = (SceneAnimation)MemberwiseClone();
            copy.HasImportedCurves = true;
            copy.ImportedCurves = Array.AsReadOnly(curves.ToArray());
            if (copy.ImportedCurves.Any(c => c == null))
                throw new InvalidDataException("Missing imported curve.");
            if (AdditiveReference is { UsesPreview: false } reference)
                copy.AdditiveReference = new AdditiveReferencePose(reference.Frame, copy, null);
            return copy;
        }

        public SceneHumanMotion? HumanMotion { get; private set; }

        public SceneAnimation WithHumanMotion(SceneHumanMotion motion)
        {
            if (motion == null) throw new ArgumentNullException(nameof(motion));
            if (motion.Samples.Count != SampleCount) throw new InvalidDataException("Human motion does not match the clip grid.");
            var copy = (SceneAnimation)MemberwiseClone();
            copy.HumanMotion = motion;
            if (AdditiveReference is { UsesPreview: false } reference)
                copy.AdditiveReference = new AdditiveReferencePose(reference.Frame, copy, null);
            return copy;
        }

        public SceneHumanRoot SampleHumanRoot(double time)
        {
            var roots = HumanMotion?.RootMotion;
            if (roots == null || roots.Count == 0) throw new InvalidOperationException("No Humanoid root motion.");
            var (first, second, amount) = SampleInterval(time, roots.Count);
            if (amount == 0) return roots[first];
            return new SceneHumanRoot(Lerp(roots[first].Position, roots[second].Position, amount),
                Quaternion.Slerp(roots[first].Rotation, roots[second].Rotation, (float)amount));
        }

        public SceneHumanPose SampleHumanPose(double time)
        {
            var motion = HumanMotion ?? throw new InvalidOperationException("The clip has no human motion.");
            var (first, second, amount) = SampleInterval(time, motion.Samples.Count);
            var a = motion.Samples[first];
            if (amount == 0 || first == second) return a;
            if (motion.SourceCurves.Count != 0) return motion.Evaluate((float)time);
            var b = motion.Samples[second];
            var muscles = new float[a.Muscles.Count];
            for (int i = 0; i < muscles.Length; i++) muscles[i] = Lerp(a.Muscles[i], b.Muscles[i], amount);
            var goals = new SceneHumanGoal[a.Goals.Count];
            for (int i = 0; i < goals.Length; i++)
                goals[i] = new SceneHumanGoal(Lerp(a.Goals[i].Position, b.Goals[i].Position, amount),
                    Quaternion.Slerp(a.Goals[i].Rotation, b.Goals[i].Rotation, (float)amount));
            return new SceneHumanPose(Lerp(a.BodyPosition, b.BodyPosition, amount),
                Quaternion.Slerp(a.BodyRotation, b.BodyRotation, (float)amount), muscles, goals);
        }

        internal uint RequiredMinor =>
            HasBounds ? 66u :
            HumanMotion != null && ImportedCurves.Any(c => c.SharesCurve(HumanMotion)) ? 65u :
            HumanMotion?.HasOmittedChannels == true ? 64u :
            Legacy || WrapMode != ClipWrap.Default || HasImportedCurves && ImportedCurves.Count == 0 ? 60u :
            RootSettings.Mirror || RootSettings.HeightFromFeet ? 57u :
            HumanMotion?.RootMotion.Count > 0 ? 56u :
            ImportedCurves.Count != 0 ? 55u :
            Properties.Any(t => t.MaterialSlot >= 0) ? 52u :
            Properties.Any(t => t.ConstraintIndex >= 0) ? 51u :
            BlendShapes.Any(t => t.NameOccurrence != 0) ? 38u :
            HumanMotion?.SourceCurves.Count > 0 || AnimatorCurves.Any(c => c.PreWrap > CurveWrap.ClampForever || c.PostWrap > CurveWrap.ClampForever) ? 35u :
            HumanMotion != null ? (HumanMotion.Samples[0].Goals.Count != 0 ? 34u : 33u) :
            AdditiveReference != null ? 32u :
            LoopPose || CycleOffset != 0 ? 31u :
            !RootSettings.IsDefault ? 30u :
            Motion != null ? 29u :
            AnimatorCurves.Count != 0 ? 28u :
            Mask != null ? 27u :
            Events.Count != 0 ? 26u :
            Properties.Any(t => t.Frames.Count != 0 || t.Property >= AnimatedProperty.CameraFieldOfView) ? 20u :
            Properties.Count != 0 ? 19u :
            Visibility.Count != 0 ? 16u :
            TakeName.Length != 0 || LoopTime ? 14u : 10u;

        public SceneAnimation(string name, double startTime, double duration, double frameRate,
            IEnumerable<TransformTrack> transforms, IEnumerable<BlendShapeTrack>? blendShapes = null)
            : this(name, startTime, duration, frameRate, transforms, blendShapes, "", false) { }

        public SceneAnimation(string name, double startTime, double duration, double frameRate,
            IEnumerable<TransformTrack> transforms, IEnumerable<BlendShapeTrack>? blendShapes,
            string takeName, bool loopTime)
            : this(name, startTime, duration, frameRate, transforms, blendShapes, takeName, loopTime, null) { }

        public SceneAnimation(string name, double startTime, double duration, double frameRate,
            IEnumerable<TransformTrack> transforms, IEnumerable<BlendShapeTrack>? blendShapes,
            string takeName, bool loopTime, IEnumerable<VisibilityTrack>? visibility)
            : this(name, startTime, duration, frameRate, transforms, blendShapes, takeName, loopTime, visibility, null) { }

        public SceneAnimation(string name, double startTime, double duration, double frameRate,
            IEnumerable<TransformTrack> transforms, IEnumerable<BlendShapeTrack>? blendShapes,
            string takeName, bool loopTime, IEnumerable<VisibilityTrack>? visibility, IEnumerable<PropertyTrack>? properties)
            : this(name, startTime, duration, frameRate, transforms, blendShapes, takeName, loopTime, visibility, properties, null) { }

        public SceneAnimation(string name, double startTime, double duration, double frameRate,
            IEnumerable<TransformTrack> transforms, IEnumerable<BlendShapeTrack>? blendShapes,
            string takeName, bool loopTime, IEnumerable<VisibilityTrack>? visibility, IEnumerable<PropertyTrack>? properties,
            IEnumerable<SceneAnimationEvent>? events)
            : this(name, startTime, duration, frameRate, transforms, blendShapes, takeName, loopTime, visibility, properties, events, null) { }

        public SceneAnimation(string name, double startTime, double duration, double frameRate,
            IEnumerable<TransformTrack> transforms, IEnumerable<BlendShapeTrack>? blendShapes,
            string takeName, bool loopTime, IEnumerable<VisibilityTrack>? visibility, IEnumerable<PropertyTrack>? properties,
            IEnumerable<SceneAnimationEvent>? events, SceneAnimationMask? mask)
            : this(name, startTime, duration, frameRate, transforms, blendShapes, takeName, loopTime, visibility, properties, events, mask, null) { }

        public SceneAnimation(string name, double startTime, double duration, double frameRate,
            IEnumerable<TransformTrack> transforms, IEnumerable<BlendShapeTrack>? blendShapes,
            string takeName, bool loopTime, IEnumerable<VisibilityTrack>? visibility, IEnumerable<PropertyTrack>? properties,
            IEnumerable<SceneAnimationEvent>? events, SceneAnimationMask? mask,
            IEnumerable<AnimatorCurve>? animatorCurves)
            : this(name, startTime, duration, frameRate, transforms, blendShapes, takeName, loopTime, visibility,
                properties, events, mask, animatorCurves, null) { }

        public SceneAnimation(string name, double startTime, double duration, double frameRate,
            IEnumerable<TransformTrack> transforms, IEnumerable<BlendShapeTrack>? blendShapes,
            string takeName, bool loopTime, IEnumerable<VisibilityTrack>? visibility, IEnumerable<PropertyTrack>? properties,
            IEnumerable<SceneAnimationEvent>? events, SceneAnimationMask? mask,
            IEnumerable<AnimatorCurve>? animatorCurves, SceneMotion? motion)
            : this(name, startTime, duration, frameRate, transforms, blendShapes, takeName, loopTime, visibility,
                properties, events, mask, animatorCurves, motion, null) { }

        public SceneAnimation(string name, double startTime, double duration, double frameRate,
            IEnumerable<TransformTrack> transforms, IEnumerable<BlendShapeTrack>? blendShapes,
            string takeName, bool loopTime, IEnumerable<VisibilityTrack>? visibility, IEnumerable<PropertyTrack>? properties,
            IEnumerable<SceneAnimationEvent>? events, SceneAnimationMask? mask,
            IEnumerable<AnimatorCurve>? animatorCurves, SceneMotion? motion, RootMotionSettings? rootSettings)
            : this(name, startTime, duration, frameRate, transforms, blendShapes, takeName, loopTime, visibility,
                properties, events, mask, animatorCurves, motion, rootSettings, false, 0) { }

        public SceneAnimation(string name, double startTime, double duration, double frameRate,
            IEnumerable<TransformTrack> transforms, IEnumerable<BlendShapeTrack>? blendShapes,
            string takeName, bool loopTime, IEnumerable<VisibilityTrack>? visibility, IEnumerable<PropertyTrack>? properties,
            IEnumerable<SceneAnimationEvent>? events, SceneAnimationMask? mask,
            IEnumerable<AnimatorCurve>? animatorCurves, SceneMotion? motion, RootMotionSettings? rootSettings,
            bool loopPose, float cycleOffset)
        {
            if (!float.IsFinite(cycleOffset)) throw new InvalidDataException("Invalid cycle offset.");
            LoopPose = loopPose;
            CycleOffset = cycleOffset;
            RootSettings = rootSettings ?? RootMotionSettings.Default;
            Motion = motion;
            AnimatorCurves = animatorCurves == null ? Array.Empty<AnimatorCurve>() : Array.AsReadOnly(animatorCurves.ToArray());
            if (AnimatorCurves.Any(c => c.Keys.Count != 0 && c.Keys[c.Keys.Count - 1].Time > duration))
                throw new InvalidDataException("Animator key exceeds the clip duration.");
            Mask = mask;
            Events = events == null ? Array.Empty<SceneAnimationEvent>() : Array.AsReadOnly(events.OrderBy(e => e.Time).ToArray());
            if (Events.Count != 0 && Events[Events.Count - 1].Time > duration)
                throw new InvalidDataException("Animation event exceeds the clip duration.");
            TakeName = takeName ?? throw new ArgumentNullException(nameof(takeName));
            LoopTime = loopTime;
            if (string.IsNullOrWhiteSpace(name) || !double.IsFinite(startTime))
                throw new InvalidDataException("An animation must have a name and a finite start time.");
            Name = name;
            StartTime = startTime;
            Duration = duration;
            FrameRate = frameRate;
            SampleCount = GetSampleCount(duration, frameRate);
            Transforms = Array.AsReadOnly(transforms.ToArray());
            BlendShapes = blendShapes == null ? Array.Empty<BlendShapeTrack>() : Array.AsReadOnly(blendShapes.ToArray());
            Visibility = visibility == null ? Array.Empty<VisibilityTrack>() : Array.AsReadOnly(visibility.ToArray());
            Properties = properties == null ? Array.Empty<PropertyTrack>() : Array.AsReadOnly(properties.ToArray());
            ValidateTracks();
            // Unity samples the last keyed channel of each name, even when the
            // animation curves are connected in the opposite order.
            EffectiveBlendShapes = BlendShapes.Any(t => t.NameOccurrence != 0)
                ? Array.AsReadOnly(BlendShapes.GroupBy(t => (t.NodeId, t.ShapeName))
                    .Select(g => g.OrderBy(t => t.NameOccurrence).Last()).ToArray())
                : BlendShapes;
        }

        public static int GetSampleCount(double duration, double frameRate)
        {
            if (!double.IsFinite(duration) || duration < 0 || !double.IsFinite(frameRate) || frameRate <= 0)
                throw new InvalidDataException("Animation duration must be nonnegative and frame rate must be positive and finite.");
            double intervals = Math.Ceiling(duration * frameRate - 1e-7);
            if (intervals > int.MaxValue - 1)
                throw new InvalidDataException("Animation has too many samples.");
            return (int)intervals + 1;
        }

        /// <summary>Maps absolute playback time to a clip time and signed cycles since playback began.</summary>
        public (double Time, long Cycles) PlaybackTime(double elapsed)
        {
            if (!double.IsFinite(elapsed)) throw new ArgumentOutOfRangeException(nameof(elapsed));
            if (Legacy && Duration > 0)
            {
                if (WrapMode != ClipWrap.Loop && WrapMode != ClipWrap.PingPong)
                    return (Math.Clamp(elapsed, 0, Duration), 0);
                double pass = Math.Floor(elapsed / Duration);
                if (Math.Abs(pass) >= 9007199254740992d) throw new ArgumentOutOfRangeException(nameof(elapsed));
                double local = elapsed - pass * Duration;
                if (WrapMode == ClipWrap.PingPong)
                    return (((long)pass & 1) == 0 ? local : Duration - local, 0);
                return (local, (long)pass);
            }
            if (!LoopTime || Duration == 0) return (Math.Clamp(elapsed, 0, Duration), 0);
            double offset = CycleOffset - Math.Floor(CycleOffset);
            double phase = elapsed / Duration + offset;
            double cycles = Math.Floor(phase);
            if (Math.Abs(cycles) >= 9007199254740992d) throw new ArgumentOutOfRangeException(nameof(elapsed));
            return ((phase - cycles) * Duration, (long)cycles);
        }

        public SceneTransformSample Sample(TransformTrack track, double time)
        {
            var (first, second, amount) = SampleInterval(time, track.Samples.Count);
            var start = track.Samples[first];
            if (first == second || amount == 0) return start;
            var end = track.Samples[second];
            if (amount == 1) return end;
            var position = Lerp(start.Position, end.Position, amount);
            var rotation = Quaternion.Slerp(start.Rotation, end.Rotation, (float)amount);
            if ((track == Motion?.Root || track == Motion?.Node) && first > 0 && second + 1 < SampleCount)
            {
                // Animator motion components use cubic curves. Estimate their tangents from
                // adjacent keys on the uniform part of the grid, matching quaternion signs.
                Quaternion Align(Quaternion q) => Quaternion.Dot(start.Rotation, q) < 0 ? -q : q;
                var a = start.Rotation;
                var b = Align(end.Rotation);
                var prev = Align(track.Samples[first - 1].Rotation);
                var next = Align(track.Samples[second + 1].Rotation);
                float t = (float)amount;
                float span = second + 1 == SampleCount - 1 ? (float)(Duration * FrameRate - first) : 2;
                float weight = t * t * (3 - 2 * t);
                float left = .5f * t * (1 - t) * (1 - t);
                float right = t * t * (1 - t) / span;
                position = start.Position + (end.Position - start.Position) * weight +
                    (end.Position - track.Samples[first - 1].Position) * left -
                    (track.Samples[second + 1].Position - start.Position) * right;
                var cubic = a + (b - a) * weight + (b - prev) * left - (next - a) * right;
                if (cubic.LengthSquared() > 1e-10f) rotation = Quaternion.Normalize(cubic);
            }
            return new SceneTransformSample(position, rotation, Lerp(start.Scale, end.Scale, amount));
        }

        /// <summary>Applies one local additive track to a caller-supplied base pose at clip-relative time.</summary>
        public SceneTransformSample SampleAdditive(TransformTrack track, double time, SceneTransformSample basis, float weight)
        {
            CheckLayerWeight(weight);
            var source = AdditiveReference?.Source ?? this;
            var reference = source == this ? track : source.Transforms.SingleOrDefault(t => t.NodeId == track.NodeId)
                ?? throw new InvalidDataException("Missing additive transform reference.");
            var start = source.Sample(reference, AdditiveReference?.SampleTime ?? 0);
            var current = Sample(track, time);
            var delta = Quaternion.Inverse(start.Rotation) * current.Rotation;
            // Unity scales the tangent of the half-angle, preserving the scalar component.
            var weighted = new Quaternion(delta.X * weight, delta.Y * weight, delta.Z * weight, delta.W);
            var rotation = weight == 0 ? basis.Rotation : Quaternion.Normalize(basis.Rotation * weighted);
            return new SceneTransformSample(basis.Position + (current.Position - start.Position) * weight, rotation,
                basis.Scale + (current.Scale - start.Scale) * weight);
        }

        public float SampleAdditive(BlendShapeTrack track, double time, float basis, float weight)
        {
            CheckLayerWeight(weight);
            var source = AdditiveReference?.Source ?? this;
            var reference = source == this ? track : source.BlendShapes.SingleOrDefault(t =>
                t.NodeId == track.NodeId && t.ShapeName == track.ShapeName && t.NameOccurrence == track.NameOccurrence)
                ?? throw new InvalidDataException("Missing additive blend shape reference.");
            return basis + (Sample(track, time) - source.Sample(reference, AdditiveReference?.SampleTime ?? 0)) * weight;
        }

        public float SampleAdditive(PropertyTrack track, double time, float basis, float weight)
        {
            CheckLayerWeight(weight);
            var source = AdditiveReference?.Source ?? this;
            var reference = source == this ? track : source.Properties.SingleOrDefault(t =>
                t.NodeId == track.NodeId && t.Property == track.Property &&
                t.ConstraintIndex == track.ConstraintIndex && t.SourceIndex == track.SourceIndex && t.MaterialSlot == track.MaterialSlot)
                ?? throw new InvalidDataException("Missing additive property reference.");
            return basis + (Sample(track, time) - source.Sample(reference, AdditiveReference?.SampleTime ?? 0)) * weight;
        }

        private static void CheckLayerWeight(float weight)
        {
            if (!(weight >= 0 && weight <= 1)) throw new ArgumentOutOfRangeException(nameof(weight));
        }

        public float Sample(BlendShapeTrack track, double time)
        {
            var (first, second, amount) = SampleInterval(time, track.Samples.Count);
            return Lerp(track.Samples[first], track.Samples[second], amount);
        }

        public float Sample(PropertyTrack track, double time)
        {
            if (track.Frames.Count != 0)
            {
                if (double.IsNaN(time)) throw new ArgumentOutOfRangeException(nameof(time));
                int lo = 0, hi = track.Frames.Count - 1;
                if (time <= 0 || hi == 0) return track.Samples[0];
                if (time >= Duration) return track.Samples[hi];
                while (hi - lo > 1)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (track.Frames[mid] / FrameRate <= time) lo = mid;
                    else hi = mid;
                }
                double start = track.Frames[lo] / FrameRate;
                double end = track.Frames[hi] == SampleCount - 1 ? Duration : track.Frames[hi] / FrameRate;
                return (float)PropertyTrack.Hermite(track.Samples[lo], track.Samples[hi],
                    track.Slopes[lo], track.Slopes[hi], end - start, (time - start) / (end - start));
            }
            var (first, second, amount) = SampleInterval(time, track.Samples.Count);
            return Lerp(track.Samples[first], track.Samples[second], amount);
        }

        public float Sample(VisibilityTrack track, double time)
        {
            var (first, second, amount) = SampleInterval(time, track.Samples.Count);
            return Lerp(track.Samples[first], track.Samples[second], amount);
        }

        private (int First, int Second, double Amount) SampleInterval(double time, int count)
        {
            if (double.IsNaN(time)) throw new ArgumentOutOfRangeException(nameof(time));
            if (count != SampleCount) throw new InvalidDataException("Track length does not match the animation sample grid.");
            if (time <= 0 || count == 1) return (0, 0, 0);
            if (time >= Duration) return (count - 1, count - 1, 0);
            int first = Math.Min((int)Math.Floor(time * FrameRate), count - 2);
            double start = first / FrameRate;
            double end = first == count - 2 ? Duration : (first + 1) / FrameRate;
            return (first, first + 1, Math.Clamp((time - start) / (end - start), 0, 1));
        }

        private static float Lerp(float start, float end, double amount) => (float)((1 - amount) * start + amount * end);

        private static Vector3 Lerp(Vector3 start, Vector3 end, double amount) =>
            new Vector3(Lerp(start.X, end.X, amount), Lerp(start.Y, end.Y, amount), Lerp(start.Z, end.Z, amount));

        private void ValidateTracks()
        {
            var transformTargets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var track in Transforms)
            {
                if (!transformTargets.Add(track.NodeId))
                    throw new InvalidDataException($"Duplicate transform track for '{track.NodeId}'.");
                ValidateTransform(track);
            }
            if (Motion != null)
            {
                foreach (var track in Motion.Tracks)
                {
                    ValidateTransform(track);
                    if (track.Samples.Any(s => s.Scale != Vector3.One))
                        throw new InvalidDataException("Motion curves cannot contain scale.");
                }
            }

            void ValidateTransform(TransformTrack track)
            {
                if (string.IsNullOrWhiteSpace(track.NodeId) || track.Samples.Count != SampleCount)
                    throw new InvalidDataException($"Invalid transform track for '{track.NodeId}' in animation '{Name}'.");
                foreach (var sample in track.Samples)
                    if (!Finite(sample.Position) || !Finite(sample.Scale) ||
                        !(Math.Abs(sample.Rotation.LengthSquared() - 1) <= 0.0001f))
                        throw new InvalidDataException($"Invalid transform sample for '{track.NodeId}' in animation '{Name}'.");
            }
            var channels = new HashSet<(string, AnimatedProperty, int, int, int)>();
            foreach (var track in Properties)
                if (string.IsNullOrWhiteSpace(track.NodeId) || !channels.Add((track.NodeId, track.Property, track.ConstraintIndex, track.SourceIndex, track.MaterialSlot)) ||
                    !track.ValidGrid(SampleCount) || !track.Samples.All(float.IsFinite))
                    throw new InvalidDataException($"Invalid {track.Property} track for '{track.NodeId}' in animation '{Name}'.");
            var renderers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var track in Visibility)
                if (string.IsNullOrWhiteSpace(track.NodeId) || !renderers.Add(track.NodeId) ||
                    track.Samples.Count != SampleCount || !track.Samples.All(float.IsFinite))
                    throw new InvalidDataException($"Invalid visibility track for '{track.NodeId}' in animation '{Name}'.");
            var shapeTargets = new HashSet<(string NodeId, string ShapeName, int NameOccurrence)>();
            foreach (var track in BlendShapes)
            {
                if (string.IsNullOrWhiteSpace(track.NodeId) || string.IsNullOrWhiteSpace(track.ShapeName) ||
                    track.NameOccurrence < 0 || !shapeTargets.Add((track.NodeId, track.ShapeName, track.NameOccurrence)) || track.Samples.Count != SampleCount ||
                    !track.Samples.All(float.IsFinite))
                    throw new InvalidDataException($"Invalid blend shape track '{track.ShapeName}' for '{track.NodeId}' in animation '{Name}'.");
            }
        }

        private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

        internal static SceneAnimation FromWire(Wire.Animation data)
        {
            var clip = new SceneAnimation(data.Name, data.StartTime, data.Duration, data.FrameRate,
                data.Transforms.Select(track => new TransformTrack(track.NodeId, ReadTransforms(track.Samples))),
                data.BlendShapes.Select(track => new BlendShapeTrack(track.NodeId, track.ShapeName, track.NameOccurrence, track.Samples)),
                data.TakeName, data.LoopTime,
                data.Visibility.Select(track => new VisibilityTrack(track.NodeId, track.Samples)),
                data.Properties.Select(track => new PropertyTrack(track.NodeId, (AnimatedProperty)track.Property, track.Samples, track.Frames, track.Slopes,
                    track.HasConstraintIndex ? track.ConstraintIndex : -1, track.HasSourceIndex ? track.SourceIndex : -1,
                    track.HasMaterialSlot ? track.MaterialSlot : -1)),
                data.Events.Select(e => new SceneAnimationEvent(e.Time, e.FunctionName, e.StringParameter,
                    e.FloatParameter, e.IntParameter, e.DontRequireReceiver, e.ObjectFileId,
                    e.ObjectGuid.Length == 0 ? null : e.ObjectGuid, e.ObjectType)),
                data.Mask == null ? null : SceneAnimationMask.FromWire(data.Mask),
                data.AnimatorCurves.Select(AnimatorCurve.FromWire),
                data.Motion == null ? null : new SceneMotion(data.Motion.RootId,
                    ReadTrack(data.Motion.Root), ReadTrack(data.Motion.Node)),
                RootMotionSettings.FromWire(data.RootSettings), data.LoopPose, data.CycleOffset);
            if (data.Legacy || data.WrapMode != 0) clip = clip.WithPlayback(data.Legacy, (ClipWrap)data.WrapMode);
            if (data.LocalBounds.Count != 0) clip.LocalBounds = SceneBounds.FromWire(data.LocalBounds);
            if (data.EmptyBindings && data.ImportedCurves.Count != 0) throw new InvalidDataException("Conflicting curve presence.");
            if (data.HumanMotion != null) clip.HumanMotion = SceneHumanMotion.FromWire(data.HumanMotion, clip.SampleCount);
            clip.HasImportedCurves = data.EmptyBindings || data.ImportedCurves.Count != 0;
            if (data.ImportedCurves.Count != 0)
                clip.ImportedCurves = Array.AsReadOnly(data.ImportedCurves.Select(c => BoundCurve.FromWire(c, clip.HumanMotion)).ToArray());
            return clip;
        }

        private static TransformTrack? ReadTrack(Wire.Animation.Types.TransformTrack? track) =>
            track == null ? null : new TransformTrack(track.NodeId, ReadTransforms(track.Samples));

        private static IEnumerable<SceneTransformSample> ReadTransforms(RepeatedField<float> samples)
        {
            if (samples.Count % TransformWidth != 0)
                throw new InvalidDataException("Expected ten components in each animation transform sample.");
            for (int i = 0; i < samples.Count; i += TransformWidth)
                yield return new SceneTransformSample(new Vector3(samples[i], samples[i + 1], samples[i + 2]),
                    new Quaternion(samples[i + 3], samples[i + 4], samples[i + 5], samples[i + 6]),
                    new Vector3(samples[i + 7], samples[i + 8], samples[i + 9]));
        }

        internal void WriteBindings(Wire.Animation data)
        {
            data.EmptyBindings = HasImportedCurves && ImportedCurves.Count == 0;
            data.ImportedCurves.Clear();
            data.ImportedCurves.Add(ImportedCurves.Select(c => c.ToWire(HumanMotion)));
        }

        internal Wire.Animation ToWire()
        {
            var data = new Wire.Animation
            {
                Name = Name, StartTime = StartTime, Duration = Duration, FrameRate = FrameRate,
                Legacy = Legacy, WrapMode = (uint)WrapMode,
                HumanMotion = HumanMotion?.ToWire(),
                RootSettings = RootSettings.ToWire(), LoopPose = LoopPose, CycleOffset = CycleOffset,
                AnimatorCurves = { AnimatorCurves.Select(c => c.ToWire()) },
                TakeName = TakeName, LoopTime = LoopTime, Mask = Mask?.ToWire(), Events = { Events.Select(e => e.ToWire()) }
            };
            if (HasBounds) data.LocalBounds.Add(LocalBounds.ToWire());
            WriteBindings(data);
            foreach (var track in Transforms) data.Transforms.Add(WriteTrack(track));
            if (Motion != null)
                data.Motion = new Wire.Animation.Types.Motion
                {
                    RootId = Motion.RootId,
                    Root = Motion.Root == null ? null : WriteTrack(Motion.Root),
                    Node = Motion.Node == null ? null : WriteTrack(Motion.Node)
                };

            static Wire.Animation.Types.TransformTrack WriteTrack(TransformTrack track)
            {
                var entry = new Wire.Animation.Types.TransformTrack { NodeId = track.NodeId };
                foreach (var sample in track.Samples)
                {
                    var position = sample.Position;
                    var rotation = sample.Rotation;
                    var scale = sample.Scale;
                    entry.Samples.Add(position.X);
                    entry.Samples.Add(position.Y);
                    entry.Samples.Add(position.Z);
                    entry.Samples.Add(rotation.X);
                    entry.Samples.Add(rotation.Y);
                    entry.Samples.Add(rotation.Z);
                    entry.Samples.Add(rotation.W);
                    entry.Samples.Add(scale.X);
                    entry.Samples.Add(scale.Y);
                    entry.Samples.Add(scale.Z);
                }
                return entry;
            }
            foreach (var track in BlendShapes)
            {
                var entry = new Wire.Animation.Types.BlendShapeTrack { NodeId = track.NodeId, ShapeName = track.ShapeName, NameOccurrence = track.NameOccurrence };
                entry.Samples.AddRange(track.Samples);
                data.BlendShapes.Add(entry);
            }
            foreach (var track in Visibility)
            {
                var entry = new Wire.Animation.Types.VisibilityTrack { NodeId = track.NodeId };
                entry.Samples.AddRange(track.Samples);
                data.Visibility.Add(entry);
            }
            foreach (var track in Properties)
            {
                var entry = new Wire.Animation.Types.PropertyTrack { NodeId = track.NodeId, Property = (uint)track.Property };
                entry.Samples.AddRange(track.Samples);
                if (track.ConstraintIndex >= 0) entry.ConstraintIndex = track.ConstraintIndex;
                if (track.SourceIndex >= 0) entry.SourceIndex = track.SourceIndex;
                if (track.MaterialSlot >= 0) entry.MaterialSlot = track.MaterialSlot;
                entry.Frames.AddRange(track.Frames);
                entry.Slopes.AddRange(track.Slopes);
                data.Properties.Add(entry);
            }
            return data;
        }
    }

    public sealed partial class SceneDocument
    {
        private readonly List<SceneAnimation> animations = new();
        private readonly Dictionary<SceneAnimation, uint> previewIds = new();

        private void LoadAnimations()
        {
            var previews = new List<SceneAnimation>();
            foreach (var item in Data.AnimationPreviews)
            {
                if (item.AdditiveReference != null) throw new InvalidDataException("Nested additive preview.");
                var source = SceneAnimation.FromWire(item);
                previews.Add(source);
                previewIds.Add(source, (uint)previews.Count);
            }
            var used = new HashSet<uint>();
            foreach (var item in Data.Animations)
            {
                var clip = SceneAnimation.FromWire(item);
                if (item.AdditiveReference is { } reference)
                {
                    if (reference.Preview > previews.Count) throw new InvalidDataException("Missing additive preview.");
                    if (reference.Preview != 0) used.Add(reference.Preview);
                    clip = clip.WithAdditiveReference(reference.Frame,
                        reference.Preview == 0 ? null : previews[(int)reference.Preview - 1]);
                }
                animations.Add(clip);
            }
            if (used.Count != previews.Count) throw new InvalidDataException("Unused additive preview.");
        }

        public IReadOnlyList<SceneAnimation> Animations { get; }

        public void SetPlayback(int animationIndex, bool legacy, ClipWrap wrapMode) =>
            SetPlayback(animationIndex, legacy, wrapMode, animations[animationIndex].LocalBounds);

        public void SetPlayback(int animationIndex, bool legacy, ClipWrap wrapMode, SceneBounds localBounds)
        {
            var clip = animations[animationIndex].WithPlayback(legacy, wrapMode, localBounds);
            var bounds = Data.Animations[animationIndex].LocalBounds;
            bounds.Clear();
            if (localBounds.Center != Vector3.Zero || localBounds.Extents != Vector3.Zero) bounds.Add(localBounds.ToWire());
            Data.Animations[animationIndex].Legacy = legacy;
            Data.Animations[animationIndex].WrapMode = (uint)wrapMode;
            animations[animationIndex] = clip;
            Manifest.Minor = Math.Max(Manifest.Minor, clip.RequiredMinor);
        }

        public void SetImportedCurves(int animationIndex, IEnumerable<BoundCurve> curves) =>
            SetImportedCurves(animationIndex, curves, null);

        /// <summary>Updates a slice and optionally the shared take used by all its additive references.</summary>
        public void SetImportedCurves(int animationIndex, IEnumerable<BoundCurve> curves,
            IEnumerable<BoundCurve>? previewCurves)
        {
            var clip = animations[animationIndex].WithImportedCurves(curves);
            if (previewCurves != null)
            {
                if (clip.AdditiveReference is not { UsesPreview: true } reference)
                    throw new InvalidDataException("The clip has no external additive reference.");
                var previous = reference.Source;
                var preview = previous.WithImportedCurves(previewCurves);
                uint id = previewIds[previous];
                Data.AnimationPreviews[(int)id - 1] = preview.ToWire();
                previewIds.Remove(previous);
                previewIds.Add(preview, id);
                for (int i = 0; i < animations.Count; i++)
                    if (animations[i].AdditiveReference is { UsesPreview: true } shared && shared.Source == previous)
                        animations[i] = animations[i].WithAdditiveReference(shared.Frame, preview);
                clip = clip.WithAdditiveReference(reference.Frame, preview);
                Manifest.Minor = Math.Max(Manifest.Minor, preview.RequiredMinor);
            }
            clip.WriteBindings(Data.Animations[animationIndex]);
            animations[animationIndex] = clip;
            if (Manifest.Minor < clip.RequiredMinor) Manifest.Minor = clip.RequiredMinor;
        }

        public void SetHumanMotion(int animationIndex, SceneHumanMotion motion)
        {
            var clip = animations[animationIndex].WithHumanMotion(motion);
            Data.Animations[animationIndex].HumanMotion = motion.ToWire();
            // Replacing a pose must not retarget bindings that used to share its keys.
            clip.WriteBindings(Data.Animations[animationIndex]);
            animations[animationIndex] = clip;
            if (Manifest.Minor < clip.RequiredMinor) Manifest.Minor = clip.RequiredMinor;
        }

        public void AddAnimation(SceneAnimation clip)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));
            var data = clip.ToWire();
            if (clip.AdditiveReference is { } reference)
            {
                uint id = 0;
                if (reference.UsesPreview && !previewIds.TryGetValue(reference.Source, out id))
                {
                    Data.AnimationPreviews.Add(reference.Source.ToWire());
                    Manifest.Minor = Math.Max(Manifest.Minor, reference.Source.RequiredMinor);
                    id = (uint)Data.AnimationPreviews.Count;
                    previewIds.Add(reference.Source, id);
                }
                data.AdditiveReference = new Wire.Animation.Types.AdditiveReference { Frame = reference.Frame, Preview = id };
            }
            Data.Animations.Add(data);
            animations.Add(clip);
            if (Manifest.Minor < clip.RequiredMinor) Manifest.Minor = clip.RequiredMinor;
        }

        private void ValidateAnimations()
        {
            foreach (var node in nodes)
            {
                if (node.Data.LegacyPlayer is not { } player) continue;
                if (node.GenericAvatar != null || node.HumanoidAvatar != null)
                    throw new InvalidDataException("Legacy animation cannot share a node with an Animator.");
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (int index in player.Clips)
                    if ((uint)index >= (uint)animations.Count || !animations[index].Legacy || !names.Add(animations[index].Name))
                        throw new InvalidDataException($"Invalid Legacy clip binding on '{node.Id}'.");
                Manifest.Minor = Math.Max(Manifest.Minor, 61u);
            }
            if (animations.Count == 0) return;
            var targets = nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
            foreach (var clip in animations.Concat(previewIds.Keys))
            {
                if (Manifest.Minor < clip.RequiredMinor) Manifest.Minor = clip.RequiredMinor;
                if (clip.Motion is { } motion)
                {
                    foreach (var track in motion.Tracks)
                    {
                        if (!targets.TryGetValue(track.NodeId, out var source))
                            throw new InvalidDataException("Missing motion source.");
                        int remaining = targets.Count;
                        while (source.Id != motion.RootId)
                        {
                            if (--remaining == 0 || source.ParentId == null || !targets.TryGetValue(source.ParentId, out source))
                                throw new InvalidDataException("Motion source is outside its model.");
                        }
                    }
                }
                foreach (var track in clip.Transforms)
                    if (!targets.ContainsKey(track.NodeId))
                        throw new InvalidDataException($"Unresolved transform target '{track.NodeId}' in animation '{clip.Name}'.");
                foreach (var track in clip.Properties)
                    if (!targets.TryGetValue(track.NodeId, out var target) ||
                        !track.HasTarget(target))
                        throw new InvalidDataException($"Unresolved {track.Property} target '{track.NodeId}' in animation '{clip.Name}'.");
                foreach (var track in clip.Visibility)
                    if (!targets.TryGetValue(track.NodeId, out var renderer) || renderer.MeshId.Length == 0)
                        throw new InvalidDataException($"Unresolved renderer '{track.NodeId}' in animation '{clip.Name}'.");
                foreach (var track in clip.BlendShapes)
                    if (!targets.TryGetValue(track.NodeId, out var node) || node.Deformation == null || node.Deformation.StaticMeshBounds != null ||
                        !node.Deformation.Frames.Any(frame => frame.Name == track.ShapeName && frame.NameOccurrence == track.NameOccurrence))
                        throw new InvalidDataException($"Unresolved blend shape '{track.ShapeName}' on '{track.NodeId}' in animation '{clip.Name}'.");
            }
        }
    }
}
