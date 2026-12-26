using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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

        static float Finite(float value) => float.IsFinite(value) ? value :
            throw new InvalidDataException("Nonfinite animation value.");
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

        internal readonly struct Key
        {
            internal readonly float Time, Value, In, Out;
            Key(float time, float value, float incoming)
            {
                Time = time;
                Value = value;
                In = incoming;
                Out = float.PositiveInfinity;
            }

            internal Key(float time, int pointer) : this(time, pointer, float.PositiveInfinity) { }
            internal Key WithStep() => new Key(Time, Value, In);

            internal Key(ReadOnlySpan<byte> key)
            {
                float Number(ReadOnlySpan<byte> data) =>
                    BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data));
                Time = Finite(Number(key));
                Value = Finite(Number(key.Slice(4)));
                In = Number(key.Slice(8));
                Out = Number(key.Slice(12));
                if (float.IsNaN(In) || float.IsNaN(Out))
                    throw new InvalidDataException("Invalid animation tangent.");
            }

            // A segment is a cubic in seconds relative to this key. Infinite
            // slopes in editor keys denote a step, i.e. a constant polynomial.
            internal (float a, float b, float c) Coefficients(Key next)
            {
                if (next.Time <= Time || float.IsInfinity(Out) || float.IsInfinity(next.In)) return default;
                // Hermite coefficients on the unit interval, then convert
                // back to seconds. Keep each subtraction at player precision.
                // The player limits the inverse duration of tightly spaced keys.
                const float minDuration = .0001f;
                float dt = Math.Max(next.Time - Time, minDuration), dv = next.Value - Value;
                float left = Out * dt, right = next.In * dt;
                float inverse = 1f / dt, square = inverse * inverse;
                float a = (left + right - dv - dv) * square * inverse;
                float b = (3f * dv - left - left - right) * square;
                if (float.IsFinite(a) && float.IsFinite(b) && square != 0) return (a, b, Out);
                // Very large time spans or values can overflow intermediate
                // floats even when the resulting polynomial is representable.
                double span = Math.Max((double)next.Time - Time, minDuration), secant = ((double)next.Value - Value) / span;
                return (Finite((float)(((double)Out + next.In - 2 * secant) / (span * span))),
                    Finite((float)((3 * secant - next.In - 2.0 * Out) / span)), Out);
            }
        }

        internal static Key[] Keys(Field field)
        {
            var source = field.GetValue<ReadOnlyMemory<byte>>().Span;
            if (source.IsEmpty || source.Length % 16 != 0)
                throw new InvalidDataException("Expected one or more animation key tuples.");
            var keys = new Key[source.Length / 16];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i] = new Key(source.Slice(i * 16));
                if (keys[i].Time == float.MinValue || i > 0 && keys[i].Time <= keys[i - 1].Time)
                    throw new InvalidDataException("Expected strictly increasing animation key times.");
            }
            return keys;
        }

        // Compare all keys to the first. A step has infinite tangents and
        // stays in the stream even when both endpoints have the same value.
        internal static bool IsConstant(params Key[][] curves)
        {
            const float epsilon = 1e-6f;
            // Older captures stored the axes independently.
            if (curves.Any(c => c.Length != curves[0].Length))
                return curves.All(c => IsConstant(c));
            for (int i = 0; i < curves[0].Length; i++)
            {
                float distance = 0, incoming = 0, outgoing = 0;
                foreach (var curve in curves)
                {
                    var key = curve[i];
                    float change = key.Value - curve[0].Value;
                    distance += change * change;
                    incoming += key.In * key.In;
                    outgoing += key.Out * key.Out;
                }
                if (distance > epsilon * epsilon || incoming > epsilon * epsilon || outgoing > epsilon * epsilon)
                    return false;
            }
            return true;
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
            internal readonly Field? Muscle;
            internal readonly bool Discrete, Constant;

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
                foreach (var item in tracks)
                {
                    string name = S(item["property"]);
                    int axis = Curves.Length == 1 ? 0 : name.Length > 2 && name[^2] == '.' ? "xyzw".IndexOf(name[^1]) : -1;
                    if ((uint)axis >= Curves.Length || Curves[axis] != null)
                        throw new InvalidDataException("Invalid or repeated animation channel.");
                    var keys = Curves[axis] = Keys(item["keys"]);
                    // A trimmed clip may start and stop inside a segment.
                    var range = item.Children.SingleOrDefault(f => f.Name == "range");
                    Values[axis] = range == null ? (keys[0].Value, keys[^1].Value)
                        : (F(range["start"]), F(range["stop"]));
                    if (item.Children.SingleOrDefault(f => f.Name == "muscle") is { } muscle)
                    {
                        if (Class != 95 || Custom != 8 || (uint)(Attribute - 42) >= 95 ||
                            I(muscle["index"]) != Attribute - 42)
                            throw new InvalidDataException("Invalid humanoid muscle.");
                        Muscle = muscle;
                    }
                    var reference = item.Children.SingleOrDefault(f => f.Name == "reference");
                    if (reference != null) ReferenceValues[axis] = F(reference);
                }
                if (Curves.Any(c => c == null)) throw new InvalidDataException("Incomplete transform binding.");
                if (Class == 4 && Attribute == 2) RotationSteps(Curves);
                Constant = IsConstant(Curves);
                if (Constant)
                    for (int i = 0; i < Curves.Length; i++)
                        Values[i] = (Curves[i][0].Value, Curves[i][0].Value);
            }
        }

        static void Pose(BinaryWriter w, IReadOnlyList<Binding> bindings, Field? motion)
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
                    float value = binding.Muscle is { } muscle ? F(muscle["delta"]) : Finite(first - last);
                    delta[index - 42] = binding.Constant ? 0 : value;
                }
            }
            void Muscles(int first, int count)
            {
                w.Write(count);
                for (int i = first; i < first + count; i++) w.Write(delta[i]);
            }
            Field? Optional(string name) => motion?.Children.SingleOrDefault(f => f.Name == name);
            void Vector(Field values, int size)
            {
                if (values.ElementType != "float" || values.Children.Count != size)
                    throw new InvalidDataException($"Invalid motion field {values.Name}.");
                foreach (var component in values.Children) w.Write(F(component));
            }
            void Transform(string? name = null)
            {
                if (name != null && Optional(name) is { } transform) Vector(transform, 7);
                else { Zero(w, 6); w.Write(1f); }
                for (int i = 0; i < 3; i++) w.Write(1f); // Unit scale
            }
            Transform("m_RootX");
            Zero(w, 7);
            w.Write(4);
            for (int i = 0; i < 4; i++) { Transform($"m_GoalArray[{i}]"); Zero(w, 6); }
            for (int i = 0; i < 2; i++) { Transform(); Muscles(55 + i * 20, 20); Zero(w, 4); }
            Muscles(0, 55);
            w.Write(21);
            foreach (float value in translation) w.Write(value);
            Transform("m_StartX");
            Transform("m_StopX");
            Transform("m_LeftFootStartX");
            Transform("m_RightFootStartX");
            if (Optional("m_AverageSpeed") is { } speed) Vector(speed, 3);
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
            // Discrete keys index the PPtr table and are never interpolated.
            // They follow the ordinary streamed channels and precede constants.
            var bindings = numeric.Where(b => !b.Constant).Concat(slots).Concat(numeric.Where(b => b.Constant)).ToArray();
            var channels = bindings.SelectMany(b => b.Curves).ToArray();
            bool empty = channels.Length == 0;
            float begin = empty ? 0 : channels.Min(c => c[0].Time);
            float end = empty ? 0 : channels.Max(c => c[^1].Time);
            // A curve entirely before the origin retains a zero start and
            // a negative stop equal to its last key. Reject other inversions.
            if (stop < start && (start != 0 || stop != end))
                throw new InvalidDataException("Invalid clip playback range.");
            float framesInSpan = (end - begin) * rate;
            if (framesInSpan >= int.MaxValue) throw new InvalidDataException("Animation key span is too long.");
            int streamed = numeric.Where(b => !b.Constant).Sum(b => b.Curves.Length) + slots.Length;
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
            int constants = channels.Length - streamed;
            Text(w, S(clip["name"]));
            w.Write(false); w.Write(false); // Non-legacy, uncompressed curves
            w.Write(clip.Fields.SingleOrDefault(f => f.Name == "m_UseHighQualityCurve")?.GetValue<bool>() ?? true);
            Align(w, 4);
            Zero(w, 7);
            w.Write(rate); w.Write(I(clip["wrap"]));
            foreach (var item in bounds) w.Write(F(item));
            // The player allocates the pose, scalar values and start/stop
            // deltas separately from the serialized bindings.
            w.Write(empty ? 0 : checked(2528 + 4 * (words + constants) + 8 * channels.Length));
            var motion = clip.Fields.SingleOrDefault(f => f.Name == "motionSettings");
            if (motion != null && motion.TypeName != "Motion")
                throw new InvalidDataException("Invalid animation motion settings.");
            Pose(w, numeric, motion);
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
            w.Write(empty ? 0 : (int)framesInSpan + 2);
            w.Write(0); w.Write(empty ? 0f : rate); w.Write(begin); w.Write(0);
            w.Write(constants);
            for (int i = streamed; i < channels.Length; i++) w.Write(channels[i][0].Value);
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
