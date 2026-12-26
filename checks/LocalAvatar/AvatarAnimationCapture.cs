using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Unilacrum;
using F = Unilacrum.SnapshotField;
using Object = UnityEngine.Object;

public sealed partial class AvatarPlaybackCapture
{
    // Ask the public curve API to bind one property at a time. The compiled
    // binding order of a full clip need not follow its list of editor curves.
    readonly Dictionary<(Type, string, bool), F> targets = new Dictionary<(Type, string, bool), F>();

    F Target(EditorCurveBinding binding)
    {
        var id = (binding.type, binding.propertyName, binding.path.Length == 0);
        if (targets.TryGetValue(id, out F result)) return result;
        var probe = new AnimationClip();
        try
        {
            if (binding.isPPtrCurve)
                AnimationUtility.SetObjectReferenceCurve(probe, binding, new[] { new ObjectReferenceKeyframe { time = 0 } });
            else AnimationUtility.SetEditorCurve(probe, binding, AnimationCurve.Linear(0, 0, 1, 1));
            using var source = new SerializedObject(probe);
            using var bindings = source.FindProperty("m_ClipBindingConstant.genericBindings");
            if (bindings == null || bindings.arraySize != 1)
                throw new InvalidDataException($"Cannot resolve {binding.type.Name} animation binding.");
            using var entry = bindings.GetArrayElementAtIndex(0);
            int Value(string name)
            {
                using var v = entry.FindPropertyRelative(name);
                return v.intValue;
            }
            if (Value("isSerializeReferenceCurve") != 0 || (Value("isPPtrCurve") != 0) != binding.isPPtrCurve ||
                Value("isIntCurve") != 0)
                throw new NotSupportedException("Expected a float, transform or material slot curve.");
            int type = Value("typeID");
            result = F.Group("target", "Property", new[] {
                Number("class", type), Number("attribute", Value("attribute")), Number("custom", Value("customType")),
                Text("script", type == 114 ? binding.type.FullName : "")
            });
            targets.Add(id, result);
            return result;
        }
        finally { Object.DestroyImmediate(probe); }
    }

    static byte[] Keys(AnimationCurve curve, float rate)
    {
        var keys = curve.keys;
        if (keys.Length == 0) throw new InvalidDataException("Empty animation curve.");
        // Each little-endian tuple is time, value, incoming and outgoing slope.
        // Resample weighted segments with Unity's evaluator at the clip rate.
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Key(float t, float v, float incoming, float outgoing)
        {
            writer.Write(t); writer.Write(v); writer.Write(incoming); writer.Write(outgoing);
        }
        if (keys.Any(k => k.weightedMode != WeightedMode.None) && keys.Length > 1)
        {
            float first = keys[0].time, end = keys[keys.Length - 1].time;
            int steps = Mathf.Max(1, Mathf.CeilToInt((end - first) * rate));
            if (steps > 1000000) throw new InvalidDataException("Weighted curve is too long.");
            float t = first, v = curve.Evaluate(t), prev = 0;
            for (int i = 1; i <= steps; i++)
            {
                float next = Mathf.Lerp(first, end, (float)i / steps);
                float value = curve.Evaluate(next);
                float slope = (value - v) / (next - t);
                Key(t, v, prev, slope);
                t = next; v = value; prev = slope;
            }
            Key(end, v, prev, 0);
        }
        else foreach (var k in keys) Key(k.time, k.value, k.inTangent, k.outTangent);
        return stream.ToArray();
    }

    // Keep the intermediate products at player precision. The two ways
    // of summing the squares can round differently for X/Z and Y/W.
    static Quaternion NormalizePose(Quaternion q)
    {
        var v = new Vector4(q.x, q.y, q.z, q.w);
        var d = Vector4.Scale(v, v);
        var pairs = d + new Vector4(d.y, d.z, d.w, d.x);
        float xzLength = Mathf.Sqrt(pairs.x + pairs.z), ywLength = Mathf.Sqrt(pairs.y + pairs.w);
        if (xzLength == 0 || ywLength == 0) return Quaternion.identity;
        float xz = 1f / xzLength, yw = 1f / ywLength;
        return new Quaternion(q.x * xz, q.y * yw, q.z * xz, q.w * yw);
    }

    // Quaternion product, with the components grouped the same way as
    // the relative rotations in a player clip.
    static Quaternion PoseProduct(Quaternion a, Quaternion b)
    {
        var first = new Vector4(a.y * b.z, a.z * b.x, a.w * b.z, a.w * b.w);
        var second = new Vector4(a.z * b.y, a.x * b.z, a.y * b.x, a.x * b.x);
        var third = new Vector4(a.w * b.x, a.w * b.y, a.z * b.w, -a.z * b.z);
        var fourth = new Vector4(a.x * b.w, a.y * b.w, a.x * b.y, -a.y * b.y);
        var product = first - second + third + fourth;
        return new Quaternion(product.x, product.y, product.z, product.w);
    }

    static Vector3 RotateDelta(Quaternion q, Vector3 v)
    {
        // Form the three columns of the rotation minus identity. Apply
        // the correction to v without first rounding the diagonal of R.
        var p = new Vector3(q.x, q.y, q.z);
        var square = Vector3.Scale(p, p);
        var diag = -2f * (new Vector3(square.y, square.z, square.x) + new Vector3(square.z, square.x, square.y));
        var products = Vector3.Scale(p, new Vector3(q.y, q.z, q.x));
        var spin = new Vector3(q.z, q.x, q.y) * q.w;
        var plus = 2f * (products + spin);
        var minus = 2f * (products - spin);
        var x = new Vector3(diag.x, plus.x, minus.z);
        var y = new Vector3(minus.x, diag.y, plus.y);
        var z = new Vector3(plus.z, minus.y, diag.z);
        return (v + x * v.x) + (y * v.y + z * v.z);
    }

    // The editor exposes the root and IK tracks as individual Animator
    // curves. Sample the endpoints before any weighted keys are resampled.
    static F MotionSettings(AnimationClip clip, Dictionary<int, (float first, float last)> tracks)
    {
        (Vector3 t, Quaternion q) Pose(int index, bool end = false)
        {
            float Sample(int offset, float fallback = 0) => tracks.TryGetValue(index + offset, out var values)
                ? (end ? values.last : values.first) : fallback;
            var t = new Vector3(Sample(0), Sample(1), Sample(2));
            var q = new Quaternion(Sample(3), Sample(4), Sample(5), Sample(6, 1));
            return (t, NormalizePose(q));
        }
        F Transform(string name, (Vector3 t, Quaternion q) pose) => Items(name, "float",
            new[] { pose.t.x, pose.t.y, pose.t.z, pose.q.x, pose.q.y, pose.q.z, pose.q.w }
                .Select(v => Float("data", v)));
        F Delta(string name, int index)
        {
            var first = Pose(index);
            var last = Pose(index, end: true);
            var inverse = new Quaternion(-last.q.x, -last.q.y, -last.q.z, last.q.w);
            return Transform(name, (RotateDelta(inverse, first.t - last.t), PoseProduct(inverse, first.q)));
        }
        var speed = clip.averageSpeed;
        var fields = new List<F> {
            Items("m_AverageSpeed", "float", new[] { speed.x, speed.y, speed.z }.Select(v => Float("data", v))),
            Float("m_AverageAngularSpeed", clip.averageAngularSpeed)
        };
        // Binding 0..6 is motion, 7..13 is root. The four goals are
        // left foot, right foot, left hand and right hand, in that order.
        bool HasPose(int index) => tracks.Keys.Any(i => i >= index && i < index + 7);
        if (HasPose(7))
        {
            fields.Add(Transform("m_StartX", Pose(7)));
            fields.Add(Transform("m_StopX", Pose(7, end: true)));
            if (clip.humanMotion) fields.Add(Delta("m_RootX", 7));
        }
        if (HasPose(14)) fields.Add(Transform("m_LeftFootStartX", Pose(14)));
        if (HasPose(21)) fields.Add(Transform("m_RightFootStartX", Pose(21)));
        for (int i = 0; i < 4; i++)
            if (HasPose(14 + 7 * i)) fields.Add(Delta($"m_GoalArray[{i}]", 14 + 7 * i));
        return F.Group("motionSettings", "Motion", fields);
    }

    ObjectSnapshot Clip(AnimationClip clip, string key)
    {
        if (clip.legacy || clip.events.Length != 0)
            throw new NotSupportedException("Expected a non-legacy clip without events.");
        var settings = AnimationUtility.GetAnimationClipSettings(clip);
        var reference = settings.hasAdditiveReferencePose ? settings.additiveReferencePoseClip : null;
        if (settings.hasAdditiveReferencePose && !reference)
            throw new InvalidDataException("Missing additive reference clip.");
        using var source = new SerializedObject(clip);
        using var generic = source.FindProperty("m_HasGenericRootTransform");
        using var motion = source.FindProperty("m_HasMotionFloatCurves");
        using var origin = source.FindProperty("m_AnimationClipSettings.m_StartAtOrigin");
        using var quality = source.FindProperty("m_UseHighQualityCurve");
        string path = AssetDatabase.GetAssetPath(clip);
        if (!path.StartsWith("Assets/", StringComparison.Ordinal) && !path.StartsWith("Packages/", StringComparison.Ordinal))
            path = "";
        var poses = new Dictionary<int, (float first, float last)>();
        // The public curve API can enumerate a muscle before a transform even
        // when the compiled clip stores the transform's three channels first.
        using var bindings = source.FindProperty("m_ClipBindingConstant.genericBindings");
        var order = new Dictionary<(int, int, int, int), int>();
        for (int i = 0; i < bindings.arraySize; i++)
        {
            using var entry = bindings.GetArrayElementAtIndex(i);
            int Part(string name)
            {
                using var part = entry.FindPropertyRelative(name);
                return part.intValue;
            }
            order.TryAdd((Part("path"), Part("typeID"), Part("attribute"), Part("customType")), i);
        }
        int Order(EditorCurveBinding binding)
        {
            var target = Target(binding);
            int Part(string name) => (int)target[name].GetValue<long>();
            var id = (Animator.StringToHash(binding.path), Part("class"), Part("attribute"), Part("custom"));
            return order.TryGetValue(id, out int index) ? index : int.MaxValue;
        }
        F Track(EditorCurveBinding binding)
        {
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            var target = Target(binding);
            var fields = new List<F> { Text("path", binding.path), Text("property", binding.propertyName),
                target, F.Scalar("keys", "float4[]", Keys(curve, clip.frameRate)) };
            float first = curve.Evaluate(settings.startTime), last = curve.Evaluate(settings.stopTime);
            if (first != curve[0].value || last != curve[curve.length - 1].value)
                fields.Add(F.Group("range", "CurveRange", new[] { Float("start", first), Float("stop", last) }));
            if (binding.type == typeof(Animator) && target["custom"].GetValue<long>() == 8)
            {
                int index = checked((int)target["attribute"].GetValue<long>());
                if (index >= 7 && index < 42)
                {
                    // Motion is sampled after the player folds nearly flat
                    // scalar tracks into the constant table.
                    float value = curve[0].value;
                    bool constant = curve.keys.All(k => Mathf.Abs(k.value - value) <= 1e-6f &&
                        Mathf.Abs(k.inTangent) <= 1e-6f && Mathf.Abs(k.outTangent) <= 1e-6f);
                    poses.Add(index, constant ? (value, value) : (first, last));
                }
                // Finger curve names differ from HumanTrait.MuscleName.
                // The bound attributes cover all 95 muscles in player order.
                if (index >= 42 && index < 137)
                    fields.Add(F.Group("muscle", "Muscle", new[] { Number("index", index - 42),
                        Float("delta", first - last) }));
            }
            if (reference)
            {
                var pose = AnimationUtility.GetEditorCurve(reference, binding);
                // A sparse reference can omit neutral muscles and blend shapes.
                if (pose == null && binding.type != typeof(Animator) &&
                    !(binding.type == typeof(SkinnedMeshRenderer) && binding.propertyName.StartsWith("blendShape.")))
                    throw new InvalidDataException("Missing channel in additive reference clip.");
                fields.Add(Float("reference", pose?.Evaluate(settings.additiveReferencePoseTime) ?? 0f));
            }
            return Row("Curve", fields.ToArray());
        }
        F MaterialTrack(EditorCurveBinding binding)
        {
            if (!typeof(Renderer).IsAssignableFrom(binding.type) ||
                !binding.propertyName.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal))
                throw new NotSupportedException("Only Renderer material slots are supported for object curves.");
            var frames = AnimationUtility.GetObjectReferenceCurve(clip, binding);
            if (frames.Length == 0 || frames.Any(k => k.value && !(k.value is Material)))
                throw new InvalidDataException("Expected material keys.");
            return Row("MaterialCurve", Text("path", binding.path), Text("property", binding.propertyName),
                Target(binding), Items("frames", "MaterialKey", frames.Select(k =>
                    Row("MaterialKey", Float("time", k.time), Ref("material", "Material", k.value)))));
        }
        var bounds = clip.localBounds;
        var clipFields = new List<F> {
            Text("name", clip.name), Text("assetPath", path), Float("rate", clip.frameRate), Number("wrap", (int)clip.wrapMode),
            Float("start", settings.startTime), Float("stop", settings.stopTime),
            Float("orientation", settings.orientationOffsetY), Float("level", settings.level),
            Float("cycle", settings.cycleOffset), Flag("mirror", settings.mirror), Flag("loop", settings.loopTime),
            Flag("blend", settings.loopBlend), Flag("blendOrientation", settings.loopBlendOrientation),
            Flag("blendY", settings.loopBlendPositionY), Flag("blendXZ", settings.loopBlendPositionXZ),
            Flag("keepOrientation", settings.keepOriginalOrientation), Flag("keepY", settings.keepOriginalPositionY),
            Flag("keepXZ", settings.keepOriginalPositionXZ), Flag("feet", settings.heightFromFeet),
            Flag("generic", generic.boolValue), Flag("motion", motion.boolValue),
            Items("bounds", "float", new[] { bounds.center.x, bounds.center.y, bounds.center.z,
                bounds.extents.x, bounds.extents.y, bounds.extents.z }.Select(v => Float("data", v))),
            Items("curves", "Curve", AnimationUtility.GetCurveBindings(clip).OrderBy(Order).Select(Track)),
            Items("materialCurves", "MaterialCurve", AnimationUtility.GetObjectReferenceCurveBindings(clip).OrderBy(Order).Select(MaterialTrack))
        };
        if (origin != null) clipFields.Add(Flag("startAtOrigin", origin.boolValue));
        if (quality != null) clipFields.Add(Flag("m_UseHighQualityCurve", quality.boolValue));
        if (poses.Count != 0 || !clip.averageSpeed.Equals(Vector3.zero) || clip.averageAngularSpeed != 0)
            clipFields.Add(MotionSettings(clip, poses));
        return new ObjectSnapshot(key, "AnimationClip", clipFields);
    }
}
