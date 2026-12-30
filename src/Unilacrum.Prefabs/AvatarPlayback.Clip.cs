// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using F = Unilacrum.SnapshotField;
using V = Unilacrum.ComponentValue;
using Kind = Unilacrum.Yaml.Wire.Node.KindOneofCase;
using Sampling = Unilacrum.AssetBundle.AnimationSampling;

namespace Unilacrum.Prefabs;

internal sealed partial class AvatarPlayback
{
    ObjectSnapshot Clip(Entry entry, string key)
    {
        // Index the top level once. Scanning past m_EditorCurves for every
        // field is expensive, and the player uses the synchronized curves.
        var fields = entry.Fields.Entries.ToDictionary(p => p.Key.Scalar, p => p.Value);
        IEnumerable<V> Sequence(string name) => fields.GetValueOrDefault(name)?.Items ?? [];
        bool Enabled(string name) => fields.GetValueOrDefault(name)?.Scalar is "1" or "true";
        var settings = fields["m_AnimationClipSettings"];
        if (Enabled("m_Legacy") || Sequence("m_Events").Any() || Sequence("m_CompressedRotationCurves").Any())
            throw new NotSupportedException("Expected an uncompressed, non-legacy clip without events.");
        var reference = Bool(settings, "m_HasAdditiveReferencePose") ? ReferencePose(entry.Id, settings) : null;
        float rate = Real(fields["m_SampleRate"].Scalar);
        if (!(rate > 0 && float.IsFinite(rate))) throw new InvalidDataException("Invalid animation sample rate.");
        float start = Num(settings, "m_StartTime"), stop = Num(settings, "m_StopTime");
        bool high = !fields.ContainsKey("m_UseHighQualityCurve") || Enabled("m_UseHighQualityCurve");
        bool loop = looping[entry.Id] = Bool(settings, "m_LoopTime");
        bool human = false;
        var poses = new Dictionary<int, (float First, float Last)>();
        var sampled = new Dictionary<int, Sampling.Key[]>();
        float begin = float.MaxValue, end = float.MinValue;
        var order = new Dictionary<(int Path, int Class, int Attribute, int Custom), int>();
        if (fields.TryGetValue("m_ClipBindingConstant", out var cached))
        {
            static int Bits(V v, string field) => unchecked((int)long.Parse(v[field].Scalar, CultureInfo.InvariantCulture));
            foreach (var b in List(cached, "genericBindings"))
                order.TryAdd((Bits(b, "path"), Int(b, "typeID"), Bits(b, "attribute"), Int(b, "customType")), order.Count);
        }
        int Rank(string path, Binding b) =>
            order.GetValueOrDefault((Hash(path), b.Class, b.Attribute, b.Custom), int.MaxValue);
        var tracks = new List<(int Rank, F Track)>();
        var slots = new List<(int Rank, F Track)>();
        foreach (var (v, property, target, axis) in NumericCurves(fields))
        {
            string path = Str(v, "path");
            var curve = v["curve"];
            var keys = ReadKeys(curve, axis, rate);
            var saved = F.Scalar("keys", "float4[]", Pack(keys));
            begin = Math.Min(begin, (float)keys[0].Time);
            end = Math.Max(end, (float)keys[^1].Time);
            float first = keys[0].Value, last = keys[^1].Value;
            var track = new List<F> { Text("path", path), Text("property", property), target.Target(), saved };
            if (start > keys[0].Time || stop < keys[^1].Time)
            {
                var channel = new AnimatorCurve(property, keys);
                first = channel.Evaluate(start);
                last = channel.Evaluate(stop);
                track.Add(F.Group("range", "CurveRange", [Float("start", first), Float("stop", last)]));
            }
            if (target is { Class: 95, Custom: 8 })
            {
                int index = target.Attribute;
                human |= index >= 14;
                if (index is >= 42 and < 137)
                    track.Add(F.Group("muscle", "Muscle", [Number("index", index - 42), Float("delta", first - last)]));
                else if (index < 42)
                {
                    var channel = Sampling.Keys(saved);
                    bool constant = Sampling.IsConstant(channel);
                    poses.Add(index, constant ? (keys[0].Value, keys[0].Value) : (first, last));
                    if (!constant && !high && Sampling.CanSample(channel, rate)) sampled.Add(index, channel);
                }
            }
            if (reference != null)
            {
                if (!reference.TryGetValue((path, property, target), out float value) &&
                    target.Class != 95 && target is not { Class: 137, Custom: 20 })
                    throw new InvalidDataException("Missing channel in additive reference clip.");
                track.Add(Float("reference", value));
            }
            tracks.Add((Rank(path, target), F.Group("data", "Curve", track)));
        }
        foreach (var curve in Sequence("m_PPtrCurves"))
        {
            const string prefix = "m_Materials.Array.data[";
            string path = Str(curve, "path"), property = curve["attribute"].Scalar;
            int type = Int(curve, "classID");
            if (type is not (25 or 137) || !property.StartsWith(prefix, StringComparison.Ordinal) || !property.EndsWith(']') ||
                !int.TryParse(property.AsSpan(prefix.Length, property.Length - prefix.Length - 1),
                    NumberStyles.None, CultureInfo.InvariantCulture, out int slot))
                throw new NotSupportedException("Expected a skinned renderer material slot curve.");
            var frames = new List<F>();
            foreach (var frame in curve["curve"].Items)
            {
                float t = Num(frame, "time");
                begin = Math.Min(begin, t);
                end = Math.Max(end, t);
                var pointer = frame["value"];
                frames.Add(Row("MaterialKey", Float("time", t),
                    Ref("material", "Material", Pointer(pointer).Local == 0 ? "" : material(pointer))));
            }
            if (frames.Count == 0) throw new InvalidDataException("Empty material curve.");
            var target = new Binding(type, slot, 21);
            entry.Projection?.MaterialRanks.Add(Rank(path, target));
            slots.Add((Rank(path, target), Row("MaterialCurve", Text("path", path), Text("property", property),
                target.Target(), Items("frames", "MaterialKey", frames))));
        }

        var bounds = fields["m_Bounds"];
        var values = new[] { bounds["m_Center"], bounds["m_Extent"] }
            .SelectMany(vector => "xyz".Select(c => Float("data", Num(vector, c.ToString()))));
        string assetPath = AssetPath(resolve(entry.Id.Guid));
        var result = new List<F>
        {
            Text("name", fields["m_Name"].Scalar), Text("assetPath", assetPath), Float("rate", rate),
            Number("wrap", int.Parse(fields["m_WrapMode"].Scalar, CultureInfo.InvariantCulture)),
            Float("start", start), Float("stop", stop), Float("orientation", Num(settings, "m_OrientationOffsetY")),
            Float("level", Num(settings, "m_Level")), Float("cycle", Num(settings, "m_CycleOffset")),
            Flag("mirror", Bool(settings, "m_Mirror")), Flag("loop", loop), Flag("blend", Bool(settings, "m_LoopBlend")),
            Flag("blendOrientation", Bool(settings, "m_LoopBlendOrientation")), Flag("blendY", Bool(settings, "m_LoopBlendPositionY")),
            Flag("blendXZ", Bool(settings, "m_LoopBlendPositionXZ")), Flag("keepOrientation", Bool(settings, "m_KeepOriginalOrientation")),
            Flag("keepY", Bool(settings, "m_KeepOriginalPositionY", true)), Flag("keepXZ", Bool(settings, "m_KeepOriginalPositionXZ")),
            Flag("feet", Bool(settings, "m_HeightFromFeet")), Flag("generic", Enabled("m_HasGenericRootTransform")),
            Flag("motion", Enabled("m_HasMotionFloatCurves")), Flag("humanMotion", human), Items("bounds", "float", values),
            Items("curves", "Curve", tracks.OrderBy(p => p.Rank).Select(p => p.Track)),
            Items("materialCurves", "MaterialCurve", slots.OrderBy(p => p.Rank).Select(p => p.Track)),
            Flag("m_UseHighQualityCurve", high)
        };
        if (Field(settings, "m_StartAtOrigin") != null) result.Add(Flag("startAtOrigin", Bool(settings, "m_StartAtOrigin")));
        if (sampled.Count > 0)
        {
            int count = Sampling.FrameCount(begin, end, rate);
            if (Sampling.Fits(count, tracks.Count + slots.Count))
                foreach (var (index, channel) in sampled)
                    poses[index] = (Sampling.SampledValue(channel, start, begin, rate, count),
                        Sampling.SampledValue(channel, stop, begin, rate, count));
        }
        if (poses.Count > 0) result.Add(MotionSettings(poses, human, stop - start, settings));
        return new ObjectSnapshot(key, "AnimationClip", result);
    }

    IEnumerable<(V Curve, string Property, Binding Target, string? Axis)> NumericCurves(Dictionary<string, V> fields)
    {
        IEnumerable<V> Sequence(string name) => fields.GetValueOrDefault(name)?.Items ?? [];
        foreach (var (list, property, attribute) in new[] {
            ("m_PositionCurves", "m_LocalPosition", 1), ("m_RotationCurves", "m_LocalRotation", 2),
            ("m_ScaleCurves", "m_LocalScale", 3), ("m_EulerCurves", "localEulerAnglesRaw", 4) })
        {
            var target = new Binding(4, attribute, attribute == 4 ? 4 : 0);
            foreach (var v in Sequence(list))
                foreach (char axis in attribute == 2 ? "xyzw" : "xyz")
                    yield return (v, property + "." + axis, target, axis.ToString());
        }
        foreach (var curve in Sequence("m_FloatCurves"))
        {
            string property = curve["attribute"].Scalar;
            yield return (curve, property, NumericBinding(curve, property), null);
        }
    }

    Dictionary<(string Path, string Property, Binding Target), float> ReferencePose(Id owner, V settings)
    {
        var id = Pointer(settings["m_AdditiveReferencePoseClip"], owner.Guid);
        var clip = Read(id, "AnimationClip");
        float time = Num(settings, "m_AdditiveReferencePoseTime");
        // The reference is sampled at authoring precision. It isn't a playable
        // dependency and does not contribute to the controller's clip table.
        var values = new Dictionary<(string, string, Binding), float>();
        foreach (var (v, property, target, axis) in NumericCurves(clip.Fields.Entries.ToDictionary(p => p.Key.Scalar, p => p.Value)))
        {
            var curve = new AnimatorCurve(property, ReadKeys(v["curve"], axis, null));
            values.Add((Str(v, "path"), property, target), curve.Evaluate(time));
        }
        return values;
    }

    internal Action<string>? WarnInvalidTangent { get; init; }
    int repairedTangents;

    AnimatorKey[] ReadKeys(V curve, string? axis, float? rate)
    {
        var keys = new List<AnimatorKey>();
        bool weighted = false;
        foreach (var frame in curve["m_Curve"].Items)
        {
            float Value(string name, float fallback = 0)
            {
                var value = Field(frame, name);
                if (value == null) return fallback;
                return Real(axis == null || value.Kind == Kind.Scalar ? value.Scalar : value[axis].Scalar);
            }
            float time = Num(frame, "time");
            if (keys.Count >= 1_000_000 || keys.Count > 0 && keys[^1].Time > time)
                throw new InvalidDataException("Unordered or oversized animation curve.");
            var mode = (CurveWeights)Int(frame, "weightedMode");
            weighted |= mode != CurveWeights.None;
            float value = Value("value");
            if (!float.IsFinite(time) || !float.IsFinite(value) || (mode & ~CurveWeights.Both) != 0)
                throw new InvalidDataException($"Invalid Animator key at index {keys.Count}: " +
                    (!float.IsFinite(time) ? "time" : !float.IsFinite(value) ? "value" : "weightedMode"));
            float Tangent(string name, float fallback, bool weight)
            {
                float v = Value(name, fallback);
                // Infinity encodes a stepped slope. NaN cannot be sampled.
                if (float.IsFinite(v) || !weight && float.IsInfinity(v)) return v;
                if (WarnInvalidTangent == null)
                    throw new InvalidDataException($"Invalid Animator key at index {keys.Count}: {name}");
                if (repairedTangents++ == 0)
                    WarnInvalidTangent($"Invalid Animator key {name} at index {keys.Count}. Using zero for NaN slopes and 1/3 for non-finite weights.");
                return fallback;
            }
            keys.Add(new AnimatorKey(time, value, Tangent("inSlope", 0, false), Tangent("outSlope", 0, false), weights: mode,
                inWeight: Tangent("inWeight", 1f / 3, true), outWeight: Tangent("outWeight", 1f / 3, true)));
        }
        if (keys.Count == 0) throw new InvalidDataException("Empty animation curve.");
        return weighted && keys.Count > 1 && rate.HasValue ? Resample(keys, rate.Value) : keys.ToArray();
    }

    // Player segments are cubic. Retain untouched keys and replace weighted
    // Bezier segments by straight pieces at frame boundaries.
    static AnimatorKey[] Resample(List<AnimatorKey> keys, float rate)
    {
        var curve = new AnimatorCurve("", keys);
        double Frame(float time) => time * rate == -.5f ? 0 : Math.Round(time * rate, MidpointRounding.AwayFromZero);
        var result = new List<AnimatorKey>();
        float incoming = keys[0].InSlope;
        for (int i = 1; i < keys.Count; i++)
        {
            var a = keys[i - 1];
            var b = keys[i];
            if (!a.Weights.HasFlag(CurveWeights.Out) && !b.Weights.HasFlag(CurveWeights.In))
            {
                result.Add(new(a.Time, a.Value, incoming, a.OutSlope));
                incoming = b.InSlope;
                continue;
            }
            double origin = Frame((float)a.Time);
            double steps = Math.Max(1, Frame((float)b.Time) - origin);
            if (!(steps <= 1_000_000 - result.Count)) throw new InvalidDataException("Oversized weighted animation curve.");
            bool step = float.IsInfinity(a.OutSlope) || float.IsInfinity(b.InSlope);
            float t = (float)a.Time, value = a.Value;
            for (int j = 1; j <= steps; j++)
            {
                float next = j == steps ? (float)b.Time : (float)(origin + j) / rate;
                float after = j == steps ? b.Value : curve.Evaluate(next);
                float slope = step || next == t ? float.PositiveInfinity : (value - after) / (t - next);
                result.Add(new(t, value, incoming, slope));
                t = next;
                value = after;
                incoming = slope;
            }
        }
        result.Add(new(keys[^1].Time, keys[^1].Value, incoming, keys[^1].OutSlope));
        return result.ToArray();
    }

    static byte[] Pack(AnimatorKey[] keys)
    {
        var bytes = new byte[checked(keys.Length * 16)];
        using var writer = new BinaryWriter(new MemoryStream(bytes));
        foreach (var k in keys)
        {
            writer.Write((float)k.Time);
            writer.Write(k.Value);
            writer.Write(k.InSlope);
            writer.Write(k.OutSlope);
        }
        return bytes;
    }
}
