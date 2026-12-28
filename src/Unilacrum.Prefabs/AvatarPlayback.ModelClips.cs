// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using F = Unilacrum.SnapshotField;
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

internal sealed partial class AvatarPlayback
{
    // Convert the samples exposed by the FBX reader into the same playback
    // bindings as .anim files. Preserve the exact last sample time,
    // even when an imported range ends between two frames.
    static ObjectSnapshot ProjectModelClip(string key, string path, SceneDocument model, SceneAnimation clip)
    {
        var paths = new Dictionary<string, string>();
        var nodes = new Dictionary<string, SceneNode>();
        foreach (var node in model.Validate())
        {
            nodes.Add(node.Id, node);
            paths.Add(node.Id, node.ParentId == null ? "" : paths[node.ParentId] is { Length: > 0 } prefix ?
                prefix + "/" + node.Name : node.Name);
        }

        var reference = clip.AdditiveReference;
        var values = reference == null ? null : ReferenceValues(reference, paths, nodes);
        var curves = new List<F>();
        var poses = new Dictionary<int, (float First, float Last)>();
        void Add(string target, string name, Binding binding, AnimatorKey[] keys)
        {
            if (keys.Length == 0) return;
            var fields = new List<F> { Text("path", target), Text("property", name), binding.Target(),
                F.Scalar("keys", "float4[]", Pack(keys)) };
            if (values != null)
            {
                if (!values.TryGetValue((target, name), out var value) && binding.Class != 95 && binding.Custom != 20)
                    throw new InvalidDataException($"No additive reference for {target}/{name} in {clip.Name}");
                fields.Add(Float("reference", value));
            }
            curves.Add(Row("Curve", fields.ToArray()));
            if (binding is { Class: 95, Custom: 8, Attribute: < 42 })
                poses.Add(binding.Attribute, (keys[0].Value, keys[^1].Value));
        }

        double Time(int index) => index == clip.SampleCount - 1 ? clip.Duration : index / clip.FrameRate;
        AnimatorKey[] Grid(IReadOnlyList<float> values, bool stepped = false)
        {
            if (values.Count == 0) return [];
            var result = new AnimatorKey[values.Count];
            float previous = 0;
            for (int i = 0; i < values.Count; i++)
            {
                float next = 0;
                if (i + 1 < values.Count)
                    next = stepped ? float.PositiveInfinity : (float)((values[i + 1] - values[i]) / (Time(i + 1) - Time(i)));
                result[i] = new AnimatorKey(Time(i), values[i], previous, next);
                previous = next;
            }
            return result;
        }

        void Transform(TransformTrack track, string? motion = null)
        {
            var samples = track.Samples;
            var rotations = new Quaternion[samples.Count];
            for (int i = 0; i < samples.Count; i++)
            {
                var q = samples[i].Rotation;
                rotations[i] = i > 0 && Quaternion.Dot(q, rotations[i - 1]) < 0 ? -q : q;
            }
            void Axes(string channel, string suffix, int attribute, int count, Func<int, int, float> read)
            {
                for (int axis = 0; axis < count; axis++)
                {
                    var name = (motion == null ? channel : motion + suffix) + "." + "xyzw"[axis];
                    var target = motion == null ? new Binding(4, attribute, 0) : new Binding(95, HumanChannels[name], 8);
                    Add(motion == null ? paths[track.NodeId] : "", name, target, Grid(
                        Enumerable.Range(0, samples.Count).Select(i => read(i, axis)).ToArray()));
                }
            }
            Axes("m_LocalPosition", "T", 1, 3, (i, axis) => samples[i].Position[axis]);
            Axes("m_LocalRotation", "Q", 2, 4, (i, axis) => rotations[i][axis]);
            if (motion == null) Axes("m_LocalScale", "", 3, 3, (i, axis) => samples[i].Scale[axis]);
        }
        foreach (var track in clip.Transforms) Transform(track);
        if (clip.Motion?.Root is { } rootTrack) Transform(rootTrack, "Root");
        if (clip.Motion?.Node is { } motionTrack) Transform(motionTrack, "Motion");
        foreach (var shape in clip.EffectiveBlendShapes)
            Add(paths[shape.NodeId], "blendShape." + shape.ShapeName, new(137, Hash(shape.ShapeName), 20), Grid(shape.Samples));
        foreach (var visibility in clip.Visibility)
            Add(paths[visibility.NodeId], "m_Enabled",
                new(nodes[visibility.NodeId].Deformation is { StaticMeshBounds: null } ? 137 : 23, Hash("m_Enabled"), 0),
                Grid(visibility.Samples, true));
        foreach (var property in clip.Properties)
        {
            var (type, name) = ModelProperty(property, nodes[property.NodeId]);
            var keys = property.Frames.Count == 0 ? Grid(property.Samples) : property.Frames.Select((frame, i) =>
                new AnimatorKey(Time(frame), property.Samples[i], property.Slopes[i], property.Slopes[i])).ToArray();
            Add(paths[property.NodeId], name, new(type, Hash(name), 0), keys);
        }
        foreach (var channel in clip.AnimatorCurves)
            Add("", channel.Name, new(95, Hash(channel.Name), 0), channel.Keys.ToArray());

        var settings = clip.RootSettings;
        var fields = new List<F>
        {
            Text("name", clip.Name), Text("assetPath", path),
            Float("rate", (float)clip.FrameRate), Number("wrap", (int)clip.WrapMode),
            Float("start", 0), Float("stop", (float)clip.Duration), Float("cycle", clip.CycleOffset),
            Float("orientation", settings.RotationOffset), Float("level", settings.HeightOffset),
            Flag("loop", clip.LoopTime), Flag("blend", clip.LoopPose), Flag("mirror", settings.Mirror),
            Flag("blendOrientation", settings.LockRootRotation), Flag("blendY", settings.LockRootHeightY),
            Flag("blendXZ", settings.LockRootPositionXZ), Flag("keepOrientation", settings.KeepOriginalOrientation),
            Flag("keepY", settings.KeepOriginalPositionY), Flag("keepXZ", settings.KeepOriginalPositionXZ),
            Flag("feet", settings.HeightFromFeet), Flag("humanMotion", false),
            Flag("generic", clip.Motion?.Root != null), Flag("motion", clip.Motion?.Node != null),
            Items("bounds", "float", clip.LocalBounds.ToWire().Select(n => Float("data", n))),
            Items("curves", "Curve", curves), Items("materialCurves", "MaterialCurve", []),
            Flag("m_UseHighQualityCurve", true)
        };
        if (poses.Count != 0)
            fields.Add(MotionSettings(poses, false, (float)clip.Duration, V.Mapping(
                ("m_LoopBlendPositionXZ", V.Text(settings.LockRootPositionXZ ? "1" : "0")),
                ("m_LoopBlendPositionY", V.Text(settings.LockRootHeightY ? "1" : "0")),
                ("m_LoopBlendOrientation", V.Text(settings.LockRootRotation ? "1" : "0")))));
        if (clip.Events.Any(e => e.ObjectParameter is { IsNull: false }))
            throw new NotSupportedException($"Object-valued FBX animation event on {clip.Name}");
        if (clip.Events.Count != 0)
            fields.Add(Items("events", "AnimationEvent", clip.Events.Select(e => Row("AnimationEvent",
                Float("time", (float)e.Time), Text("functionName", e.FunctionName), Text("stringParameter", e.StringParameter),
                Float("floatParameter", e.FloatParameter), Number("intParameter", e.IntParameter),
                Number("messageOptions", e.DontRequireReceiver ? 1 : 0)))));
        return new ObjectSnapshot(key, "AnimationClip", fields);
    }

    // The additive pose is per binding. The source can be an unsliced
    // preview take which is not itself an asset in the controller.
    static Dictionary<(string, string), float> ReferenceValues(AdditiveReferencePose pose,
        Dictionary<string, string> paths, Dictionary<string, SceneNode> nodes)
    {
        var result = new Dictionary<(string, string), float>();
        var source = pose.Source;
        double time = pose.SampleTime;
        void Transform(TransformTrack track, string? motion = null)
        {
            var sample = source.Sample(track, time);
            var path = motion == null ? paths[track.NodeId] : "";
            for (int i = 0; i < 4; i++)
            {
                string axis = "." + "xyzw"[i];
                result[(path, (motion == null ? "m_LocalRotation" : motion + "Q") + axis)] = sample.Rotation[i];
                if (i == 3) break;
                result[(path, (motion == null ? "m_LocalPosition" : motion + "T") + axis)] = sample.Position[i];
                if (motion == null) result[(path, "m_LocalScale" + axis)] = sample.Scale[i];
            }
        }
        foreach (var track in source.Transforms) Transform(track);
        if (source.Motion?.Root is { } root) Transform(root, "Root");
        if (source.Motion?.Node is { } node) Transform(node, "Motion");
        foreach (var shape in source.EffectiveBlendShapes)
            result[(paths[shape.NodeId], "blendShape." + shape.ShapeName)] = source.Sample(shape, time);
        foreach (var visibility in source.Visibility)
            result[(paths[visibility.NodeId], "m_Enabled")] = source.Sample(visibility, time);
        foreach (var property in source.Properties)
            result[(paths[property.NodeId], ModelProperty(property, nodes[property.NodeId]).Name)] = source.Sample(property, time);
        foreach (var curve in source.AnimatorCurves) result[("", curve.Name)] = curve.Evaluate(time);
        return result;
    }

    static readonly string[] LightProperties = ["m_Intensity", "m_Color.r", "m_Color.g", "m_Color.b", "m_SpotAngle", "m_Range"];
    static readonly string[] CameraProperties = ["m_FocalLength", "m_FocusDistance", "m_SensorSize.x", "m_SensorSize.y",
        "m_LensShift.x", "m_LensShift.y", "near clip plane", "far clip plane", "field of view", "orthographic size"];

    static (int Type, string Name) ModelProperty(PropertyTrack track, SceneNode node)
    {
        int index = (int)track.Property - 1;
        if (index < LightProperties.Length) return (108, LightProperties[index]);
        index -= LightProperties.Length;
        if (index < CameraProperties.Length) return (20, CameraProperties[index]);
        if (track.Property == AnimatedProperty.LookAtRoll) return (1183024399, "m_Roll");
        if (track.ConstraintIndex >= 0)
        {
            int type = node.Constraints[track.ConstraintIndex].Kind switch
            {
                ConstraintKind.Position => 1818360608,
                ConstraintKind.Rotation => 1818360609,
                ConstraintKind.Scale => 1818360610,
                ConstraintKind.Parent => 1773428102,
                ConstraintKind.Aim => 895512359,
                _ => throw new InvalidDataException("Unknown constraint type")
            };
            string suffix = track.SourceIndex >= 0 ? $"s.Array.data[{track.SourceIndex}]" : "";
            string axis = "." + "xyz"[(track.Property - AnimatedProperty.TranslationOffsetX + 3) % 3];
            string name = track.Property switch
            {
                AnimatedProperty.ConstraintWeight => "m_Weight",
                AnimatedProperty.ConstraintSourceWeight => $"m_Sources.Array.data[{track.SourceIndex}].weight",
                <= AnimatedProperty.TranslationOffsetZ => "m_TranslationOffset" + suffix + axis,
                <= AnimatedProperty.RotationOffsetZ => "m_RotationOffset" + suffix + axis,
                <= AnimatedProperty.ScaleOffsetZ => "m_ScaleOffset" + axis,
                <= AnimatedProperty.AimVectorZ => "m_AimVector" + axis,
                <= AnimatedProperty.UpVectorZ => "m_UpVector" + axis,
                _ => "m_WorldUpVector" + axis
            };
            return (type, name);
        }
        if (track.MaterialSlot == 0 && node.MaterialIds.Count == 1)
        {
            bool emission = track.Property >= AnimatedProperty.EmissionRed;
            int channel = track.Property - (emission ? AnimatedProperty.EmissionRed : AnimatedProperty.MaterialRed);
            return (node.Deformation is { StaticMeshBounds: null } ? 137 : 23,
                (emission ? "material._EmissionColor." : "material._Color.") + "rgba"[channel]);
        }
        throw new NotSupportedException($"FBX property {track.Property} on {node.Name} slot {track.MaterialSlot}");
    }
}
