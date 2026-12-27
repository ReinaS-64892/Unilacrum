// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using static Unilacrum.AssetBundle.AnimationSampling;
using static Unilacrum.AssetBundle.PrefabBundleWriter;
using Field = Unilacrum.SnapshotField;

namespace Unilacrum.AssetBundle
{
    internal static partial class AnimationWriter
    {
        static string S(Field field) => field.GetValue<string>();
        static bool B(Field field) => field.GetValue<bool>();
        static int I(Field field)
        {
            long value = field.GetValue<long>();
            return value >= int.MinValue && value <= int.MaxValue ? (int)value :
                throw new InvalidDataException($"Out of range integer at {field.Name}.");
        }

        static float F(Field field) => Finite(field.GetValue<float>());

        // Player binding paths and Animator.StringToHash use CRC32 of UTF-8.
        internal static uint Id(string name)
        {
            uint id = uint.MaxValue;
            foreach (byte c in Encoding.UTF8.GetBytes(name))
            {
                id ^= c;
                for (int i = 0; i < 8; i++)
                    id = (id >> 1) ^ ((id & 1) == 0 ? 0 : 0xedb88320U);
            }
            return ~id;
        }

        static void Zero(BinaryWriter w, int count)
        {
            for (int i = 0; i < count; i++) w.Write(0);
        }

        internal static void Mask(BinaryWriter w, ObjectSnapshot data)
        {
            Text(w, S(data["name"]));
            var body = data["body"].Children;
            if (body.Count != 13) throw new InvalidDataException("Expected 13 AvatarMask body parts.");
            w.Write(body.Count);
            foreach (var part in body) w.Write(B(part) ? 1 : 0);
            var paths = data["transforms"].Children;
            w.Write(paths.Count);
            foreach (var path in paths)
            {
                Text(w, S(path["path"]));
                w.Write(B(path["active"]) ? 1f : 0f);
            }
        }

        // A step on any quaternion component holds the entire orientation.
        static void RotationSteps(Key[][] curves)
        {
            var steps = new HashSet<float>();
            foreach (var curve in curves)
                for (int i = 0; i + 1 < curve.Length; i++)
                    if (float.IsInfinity(curve[i].Out) || float.IsInfinity(curve[i + 1].In))
                        steps.Add(curve[i].Time);
            if (steps.Count == 0) return;
            foreach (var curve in curves)
                for (int i = 0; i + 1 < curve.Length; i++)
                    if (steps.Contains(curve[i].Time)) curve[i] = curve[i].WithStep();
        }

        sealed class Binding
        {
            internal readonly uint Path;
            internal readonly string Script;
            internal readonly int Class, Attribute, Custom;
            internal readonly Key[][] Curves;
            internal readonly float?[] ReferenceValues;
            internal readonly (float Start, float Stop)[] Values;
            internal readonly float? MuscleDelta;
            internal readonly bool Discrete, Constant;
            internal bool Sampled { get; private set; }

            internal void SampleRange(float start, float stop, float begin, float rate, int frameCount)
            {
                Sampled = true;
                for (int i = 0; i < Curves.Length; i++)
                    Values[i] = (SampledValue(Curves[i], start, begin, rate, frameCount),
                        SampledValue(Curves[i], stop, begin, rate, frameCount));
            }

            Binding(Field track)
            {
                var target = track["target"];
                Path = Id(S(track["path"]));
                Script = S(target["script"]);
                Class = I(target["class"]);
                Attribute = I(target["attribute"]);
                Custom = I(target["custom"]);
                if ((uint)Custom > byte.MaxValue || Class <= 0 || (Class == 114) != (Script.Length > 0))
                    throw new InvalidDataException("Invalid animation property target.");
                int size = Class != 4 ? 1 : Attribute switch {
                    1 or 3 or 4 => 3, 2 => 4, _ => throw new InvalidDataException("Unknown transform binding.")
                };
                Curves = new Key[size][];
                ReferenceValues = new float?[size];
                Values = new (float, float)[size];
            }

            internal Binding(Field curve, IReadOnlyDictionary<string, long> materials, List<long> pointers)
                : this(curve)
            {
                Discrete = true;
                var frames = curve["frames"];
                if (Class is not (23 or 25 or 137 or 199) || Custom != 21 || Attribute < 0 ||
                    S(curve["property"]) != $"m_Materials.Array.data[{Attribute}]" ||
                    frames.ElementType != "MaterialKey" || frames.Children.Count == 0)
                    throw new InvalidDataException("Invalid material slot curve.");
                var keys = new Key[frames.Children.Count];
                for (int i = 0; i < keys.Length; i++)
                {
                    var frame = frames.Children[i];
                    float time = F(frame["time"]);
                    if (time == float.MinValue || i > 0 && time <= keys[i - 1].Time || pointers.Count > 1 << 24)
                        throw new InvalidDataException("Invalid material key sequence.");
                    string id = S(frame["material"]);
                    keys[i] = new Key(time, pointers.Count);
                    pointers.Add(id.Length == 0 ? 0 : materials[id]);
                }
                Curves[0] = keys;
                Values[0] = (keys[0].Value, keys[^1].Value);
            }

            internal Binding(IEnumerable<Field> tracks) : this(tracks.First())
            {
                if (Custom == 21) throw new InvalidDataException("Expected a discrete material curve.");
                bool scale = Class == 4 && Attribute == 3 && Custom == 0;
                foreach (var item in tracks)
                {
                    string name = S(item["property"]);
                    int axis = Curves.Length == 1 ? 0 : name.Length > 2 && name[^2] == '.' ? "xyzw".IndexOf(name[^1]) : -1;
                    if ((uint)axis >= Curves.Length || Curves[axis] != null)
                        throw new InvalidDataException("Invalid or repeated animation channel.");
                    bool scaleAxis = scale && name is "m_LocalScale.x" or "m_LocalScale.y" or "m_LocalScale.z";
                    var keys = Curves[axis] = Keys(item["keys"], scaleAxis);
                    // A trimmed clip may start and stop inside a segment.
                    var range = item.Children.SingleOrDefault(f => f.Name == "range");
                    Values[axis] = range == null ? (keys[0].Value, keys[^1].Value)
                        : (F(range["start"]), F(range["stop"]));
                    if (item.Children.SingleOrDefault(f => f.Name == "muscle") is { } muscle)
                    {
                        if (Class != 95 || Custom != 8 || (uint)(Attribute - 42) >= 95 ||
                            I(muscle["index"]) != Attribute - 42)
                            throw new InvalidDataException("Invalid humanoid muscle.");
                        MuscleDelta = F(muscle["delta"]);
                    }
                    var reference = item.Children.SingleOrDefault(f => f.Name == "reference");
                    if (reference != null) ReferenceValues[axis] = F(reference);
                }
                if (Curves.Any(c => c == null)) throw new InvalidDataException("Incomplete transform binding.");
                if (Class == 4 && Attribute == 2) RotationSteps(Curves);
                // Modular Avatar hides mesh sections with a constant NaN
                // scale on all three axes. Never interpolate this sentinel.
                if (scale && Curves.Any(c => c.Any(k => float.IsNaN(k.Value))))
                {
                    if (!Curves.All(c => c.All(k => float.IsNaN(k.Value) && k.In == 0 && k.Out == 0)))
                        throw new InvalidDataException("Expected a constant hidden scale on every axis.");
                    Constant = true;
                }
                else Constant = IsConstant(Curves);
                if (Constant)
                    for (int i = 0; i < Curves.Length; i++)
                        Values[i] = (Curves[i][0].Value, Curves[i][0].Value);
            }
        }

        static void Pose(BinaryWriter w, IReadOnlyList<Binding> bindings, Field? motion, bool humanMotion)
        {
            // HumanTrait lists the body first. The player stores both hand
            // arrays before the body in its delta pose.
            var delta = new float[95];
            var translation = new float[21 * 3];
            foreach (var binding in bindings)
            {
                if (binding.Class != 95 || binding.Custom != 8) continue;
                int index = binding.Attribute;
                var (first, last) = binding.Values[0];
                if (index >= 137 && index < 200)
                    translation[index - 137] = Finite(first - last);
                else if (index >= 42 && index < 137)
                {
                    float value = !binding.Sampled && binding.MuscleDelta is float captured ? captured : Finite(first - last);
                    delta[index - 42] = binding.Constant ? 0 : value;
                }
            }
            void Muscles(int first, int count)
            {
                w.Write(count);
                for (int i = first; i < first + count; i++) w.Write(delta[i]);
            }
            IReadOnlyList<Field>? Vector(string name, int size)
            {
                var values = motion?.Children.SingleOrDefault(f => f.Name == name);
                if (values == null) return null;
                if (values.ElementType != "float" || values.Children.Count != size)
                    throw new InvalidDataException($"Invalid motion field {values.Name}.");
                return values.Children;
            }
            void Transform(string? name = null, bool relative = false)
            {
                var transform = name == null ? null : Vector(name, 7);
                for (int i = 0; i < 7; i++)
                {
                    float value = transform != null ? F(transform[i]) : i == 6 ? 1f : 0f;
                    // The vector part of a human delta quaternion is
                    // conjugated, including the zero axes of an identity.
                    if (relative && humanMotion && i is >= 3 and < 6 && value == 0) value = -0f;
                    w.Write(value);
                }
                for (int i = 0; i < 3; i++) w.Write(1f); // Unit scale
            }
            Transform("m_RootX", relative: true);
            Zero(w, 7);
            w.Write(4);
            for (int i = 0; i < 4; i++) { Transform($"m_GoalArray[{i}]", relative: true); Zero(w, 6); }
            for (int i = 0; i < 2; i++) { Transform(); Muscles(55 + i * 20, 20); Zero(w, 4); }
            Muscles(0, 55);
            w.Write(21);
            foreach (float value in translation) w.Write(value);
            Transform("m_StartX");
            Transform("m_StopX");
            Transform("m_LeftFootStartX");
            Transform("m_RightFootStartX");
            if (Vector("m_AverageSpeed", 3) is { } speed)
                foreach (var component in speed) w.Write(F(component));
            else Zero(w, 3);
        }

        internal static void Clip(BinaryWriter w, ObjectSnapshot clip, Func<string, long> script,
            IReadOnlyDictionary<string, long> materials)
        {
            float rate = F(clip["rate"]), start = F(clip["start"]), stop = F(clip["stop"]);
            var bounds = clip["bounds"].Children;
            if (rate <= 0 || (stop - start) * rate >= int.MaxValue || bounds.Count != 6)
                throw new InvalidDataException("Invalid clip bounds or timing.");

            // A transform's scalar channels must stay contiguous, including
            // constant axes of a moving transform. There is one binding per group.
            var numeric = clip["curves"].Children.GroupBy(c => (S(c["path"]), S(c["target"]["script"]),
                I(c["target"]["class"]), I(c["target"]["attribute"]), I(c["target"]["custom"])))
                .Select(group => new Binding(group)).ToArray();
            var pointers = new List<long>();
            var slots = PlaybackPlan.MaterialCurves(clip).Select(t => new Binding(t, materials, pointers)).ToArray();
            if (slots.GroupBy(b => (b.Path, b.Class, b.Attribute)).Any(g => g.Count() != 1))
                throw new InvalidDataException("Duplicate material slot binding.");
            var all = numeric.Concat(slots).SelectMany(b => b.Curves).ToArray();
            bool empty = all.Length == 0;
            float begin = empty ? 0 : all.Min(c => c[0].Time);
            float end = empty ? 0 : all.Max(c => c[^1].Time);
            if (slots.Length != 0)
                end = Math.Max(end, MaterialEnd(slots.Max(b => b.Curves[0][^1].Time), rate));
            // A curve entirely before the origin retains a zero start and
            // a negative stop equal to its last key. Reject other inversions.
            if (stop < start && (start != 0 || stop != end))
                throw new InvalidDataException("Invalid clip playback range.");
            int frameCount = empty ? 0 : FrameCount(begin, end, rate);
            bool highQuality = clip.Fields.SingleOrDefault(f => f.Name == "m_UseHighQualityCurve")?.GetValue<bool>() ?? true;
            var moving = numeric.Where(b => !b.Constant).ToArray();
            var dense = highQuality || !Fits(frameCount, all.Length) ? Array.Empty<Binding>()
                : moving.Where(b => b.Curves.All(c => CanSample(c, rate))).ToArray();
            int sampled = dense.Sum(b => b.Curves.Length);
            foreach (var track in dense) track.SampleRange(start, stop, begin, rate, frameCount);
            // PPtr curves are discrete and follow the other streamed channels.
            var bindings = moving.Where(b => !b.Sampled).Concat(slots).Concat(dense)
                .Concat(numeric.Where(b => b.Constant)).ToArray();
            var channels = bindings.SelectMany(b => b.Curves).ToArray();
            int streamed = moving.Sum(b => b.Curves.Length) - sampled + slots.Length;
            if (streamed > ushort.MaxValue) throw new InvalidDataException("Too many streamed curves.");
            var frames = new SortedDictionary<float, List<(int curve, int key)>>();
            for (int i = 0; i < streamed; i++)
            {
                for (int j = -1; j < channels[i].Length; j++)
                {
                    if (j == 0 && i >= streamed - slots.Length) continue; // first reference is in the initial frame
                    float time = j < 0 ? float.MinValue : channels[i][j].Time;
                    if (!frames.TryGetValue(time, out var at)) frames.Add(time, at = new());
                    at.Add((i, j));
                }
            }
            int words = empty ? 0 : checked(2 + frames.Values.Sum(f => checked(2 + 5 * f.Count)));
            int constants = channels.Length - streamed - sampled;
            int samples = sampled * frameCount;
            Text(w, S(clip["name"]));
            w.Write(false); w.Write(false); // Non-legacy, uncompressed curves
            w.Write(highQuality);
            Align(w, 4);
            Zero(w, 7);
            w.Write(rate); w.Write(I(clip["wrap"]));
            foreach (var item in bounds) w.Write(F(item));
            // The player allocates the pose, scalar values and start/stop
            // deltas separately from the serialized bindings.
            w.Write(empty ? 0 : checked(2528 + 4 * (words + samples + constants) + 8 * channels.Length));
            var motion = clip.Fields.SingleOrDefault(f => f.Name == "motionSettings");
            if (motion != null && motion.TypeName != "Motion")
                throw new InvalidDataException("Invalid animation motion settings.");
            bool humanMotion = clip.Fields.SingleOrDefault(f => f.Name == "humanMotion")?.GetValue<bool>() ??
                numeric.Any(b => b.Class == 95 && b.Custom == 8 && b.Attribute is >= 14 and < 200);
            Pose(w, numeric, motion, humanMotion);
            w.Write(words);
            foreach (var frame in frames)
            {
                w.Write(frame.Key);
                w.Write(frame.Value.Count);
                foreach (var (index, j) in frame.Value)
                {
                    var keys = channels[index];
                    var (a, b, c) = j < 0 || j + 1 == keys.Length ? default : keys[j].Coefficients(keys[j + 1]);
                    w.Write(index);
                    w.Write(a); w.Write(b); w.Write(c); w.Write(keys[Math.Max(j, 0)].Value);
                }
            }
            if (!empty) { w.Write(float.PositiveInfinity); w.Write(0); }
            w.Write((ushort)(streamed - slots.Length)); w.Write((ushort)slots.Length);
            // The dense header describes the source key span, independent
            // of the playback range, even when it contains no dense samples.
            w.Write(frameCount); w.Write(sampled); w.Write(empty ? 0f : rate); w.Write(begin); w.Write(samples);
            if (sampled > 0)
            {
                var indices = new int[sampled];
                for (int frame = 0; frame < frameCount; frame++)
                {
                    float time = FrameTime(begin, frame, rate);
                    for (int i = 0; i < sampled; i++)
                        w.Write(Sample(channels[streamed + i], ref indices[i], time));
                }
            }
            w.Write(constants);
            for (int i = streamed + sampled; i < channels.Length; i++) w.Write(channels[i][0].Value);
            w.Write(start); w.Write(stop); w.Write(F(clip["orientation"]));
            w.Write(F(clip["level"])); w.Write(F(clip["cycle"]));
            w.Write(motion == null ? 0f : F(motion["m_AverageAngularSpeed"]));
            var muscles = Enumerable.Repeat(-1, 200).ToArray();
            int offset = 0;
            foreach (var binding in bindings)
            {
                if (binding.Class == 95 && binding.Custom == 8)
                {
                    if ((uint)binding.Attribute >= muscles.Length || muscles[binding.Attribute] != -1)
                        throw new InvalidDataException("Invalid humanoid channel.");
                    muscles[binding.Attribute] = offset;
                }
                offset += binding.Curves.Length;
            }
            w.Write(muscles.Length);
            foreach (int index in muscles) w.Write(index);
            w.Write(channels.Length);
            foreach (var binding in bindings)
                foreach (var (first, last) in binding.Values) { w.Write(first); w.Write(last); }
            var pose = bindings.Where(b => !b.Discrete).SelectMany(b => b.ReferenceValues).ToArray();
            if (pose.Any(v => v.HasValue))
            {
                w.Write(pose.Length);
                foreach (var value in pose) w.Write(value ?? throw new InvalidDataException("Incomplete additive pose."));
            }
            else w.Write(0);
            foreach (string name in new[] { "mirror", "loop", "blend", "blendOrientation", "blendY", "blendXZ" })
                w.Write(B(clip[name]));
            w.Write(clip.Fields.SingleOrDefault(f => f.Name == "startAtOrigin")?.GetValue<bool>() ?? true);
            foreach (string name in new[] { "keepOrientation", "keepY", "keepXZ", "feet" }) w.Write(B(clip[name]));
            Align(w, 4);

            w.Write(bindings.Length);
            foreach (var b in bindings)
            {
                w.Write(b.Path); w.Write(b.Attribute);
                Reference(w, b.Script.Length == 0 ? 0 : script(b.Script));
                w.Write(b.Class); w.Write((byte)b.Custom); w.Write(b.Discrete); w.Write((ushort)0);
            }
            w.Write(pointers.Count);
            foreach (long path in pointers) Reference(w, path);
            w.Write(B(clip["generic"])); w.Write(B(clip["motion"])); Align(w, 4);
            w.Write(0);
        }
    }
}
