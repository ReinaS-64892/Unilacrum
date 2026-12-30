// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using Field = Unilacrum.SnapshotField;

namespace Unilacrum.AssetBundle
{
    // Compiled into the capture adapter as well as the writer. A root or IK
    // pose must use the exact same endpoint samples as the player track.
    internal static class AnimationSampling
    {
        internal static float Finite(float value) => float.IsFinite(value) ? value :
            throw new InvalidDataException("Nonfinite animation value.");

        // Mono can carry extra precision within an expression. Keep the
        // product and sum separate at single precision on both runtimes.
        static float MultiplyAdd(float a, float b, float c) => (float)((float)(a * b) + c);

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

            internal Key(ReadOnlySpan<byte> key, bool allowHiddenScale)
            {
                float Number(ReadOnlySpan<byte> data) =>
                    BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data));
                Time = Finite(Number(key));
                float value = Number(key.Slice(4));
                Value = allowHiddenScale && float.IsNaN(value) ? value : Finite(value);
                In = Number(key.Slice(8));
                Out = Number(key.Slice(12));
                if (float.IsNaN(In) || float.IsNaN(Out))
                    throw new InvalidDataException("Invalid animation tangent.");
            }

            // A segment is a cubic in seconds relative to this key. Infinite
            // slopes in editor keys denote a step, i.e. a constant polynomial.
            internal (float a, float b, float c) Coefficients(Key next)
            {
                if (next.Time < Time || float.IsInfinity(Out) || float.IsInfinity(next.In)) return default;
                // Hermite coefficients on the unit interval, then convert
                // back to seconds. Keep each subtraction at player precision.
                // The player limits the inverse duration of tightly spaced keys.
                const float minDuration = .0001f;
                float dt = Math.Max(next.Time - Time, minDuration), dv = next.Value - Value;
                float left = Out * dt, right = next.In * dt;
                float inverse = 1f / dt, square = inverse * inverse;
                float a = (float)((float)(left + right) - dv);
                a = (float)(a - dv);
                a = (float)(a * square) * inverse;
                float b = MultiplyAdd(3f, dv, -left);
                b = (float)(b - left);
                b = (float)(b - right) * square;
                if (float.IsFinite(a) && float.IsFinite(b) && square != 0) return (a, b, Out);
                // Very large time spans or values can overflow intermediate
                // floats even when the resulting polynomial is representable.
                double span = Math.Max((double)next.Time - Time, minDuration), secant = ((double)next.Value - Value) / span;
                return (Finite((float)(((double)Out + next.In - 2 * secant) / (span * span))),
                    Finite((float)((3 * secant - next.In - 2.0 * Out) / span)), Out);
            }
        }

        internal static Key[] Keys(Field field, bool allowHiddenScale = false)
        {
            var source = field.GetValue<ReadOnlyMemory<byte>>().Span;
            if (source.IsEmpty || source.Length % 16 != 0)
                throw new InvalidDataException("Expected one or more animation key tuples.");
            var keys = new Key[source.Length / 16];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i] = new Key(source.Slice(i * 16), allowHiddenScale);
                // A player frame can contain several keys for one channel.
                // Keep their order: the first controls the preceding segment,
                // and the last supplies the value at the frame itself.
                if (keys[i].Time == float.MinValue || i > 0 && keys[i].Time < keys[i - 1].Time)
                    throw new InvalidDataException("Expected nondecreasing animation key times above float.MinValue.");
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
                    distance = MultiplyAdd(change, change, distance);
                    incoming = MultiplyAdd(key.In, key.In, incoming);
                    outgoing = MultiplyAdd(key.Out, key.Out, outgoing);
                }
                if (distance > epsilon * epsilon || incoming > epsilon * epsilon || outgoing > epsilon * epsilon)
                    return false;
            }
            return true;
        }

        // A streamed key costs seven words including its frame header.
        // Keep steps, sub-frame timing and long, sparse tracks in the stream.
        internal static bool CanSample(Key[] keys, float rate)
        {
            if (Frames(keys[0].Time, keys[^1].Time, rate) > 7f * keys.Length) return false;
            float period = 1f / rate;
            for (int i = 0; i < keys.Length; i++)
            {
                if (float.IsInfinity(keys[i].In) || float.IsInfinity(keys[i].Out)) return false;
                if (i == 0) continue;
                float interval = keys[i].Time - keys[i - 1].Time;
                if (interval == 0 || (float)(period - interval) > .0005f) return false;
            }
            return true;
        }

        internal static float Sample(Key[] keys, ref int index, float time)
        {
            if (time < keys[0].Time) return keys[0].Value;
            if (time >= keys[^1].Time) return keys[^1].Value;
            while (time >= keys[index + 1].Time) index++;
            var key = keys[index];
            var (a, b, c) = key.Coefficients(keys[index + 1]);
            float t = time - key.Time;
            float value = MultiplyAdd(MultiplyAdd(a, t, b), t, c);
            return Finite(MultiplyAdd(value, t, key.Value));
        }

        static float Frames(float begin, float end, float rate) => (float)((float)(end - begin) * rate);
        internal static float FrameTime(float begin, int frame, float rate) => (float)(begin + (float)(frame / rate));

        // A discrete object key occupies its entire frame. Add the period
        // before comparing with other tracks and rounding the combined span.
        internal static float MaterialEnd(float lastKey, float rate) => FrameTime(lastKey, 1, rate);

        // A sampled channel is played with linear interpolation, including
        // when a clip starts or stops between the sampled frames.
        internal static float SampledValue(Key[] keys, float time, float begin, float rate, int frameCount)
        {
            float frame = Frames(begin, time, rate);
            int i = frame <= -1 ? -1 : frame >= frameCount - 1 ? frameCount - 1 : (int)frame;
            int index = 0;
            float a = Sample(keys, ref index, FrameTime(begin, Math.Max(i, 0), rate));
            if (i < 0 || i == frameCount - 1) return a;
            float b = Sample(keys, ref index, FrameTime(begin, i + 1, rate));
            return Finite(MultiplyAdd(b - a, frame - i, a));
        }

        internal static int FrameCount(float begin, float end, float rate)
        {
            float span = Frames(begin, end, rate);
            if (!float.IsFinite(span) || span < 0 || span >= int.MaxValue)
                throw new InvalidDataException("Invalid animation key span.");
            return (int)span + 2;
        }

        // Guard against clips where a single distant key stretches a short
        // sampled track over a very large number of frames.
        internal static bool Fits(int frames, int channels) =>
            (long)frames * channels <= ScenePackage.AvatarSceneLimit / sizeof(float);
    }
}
