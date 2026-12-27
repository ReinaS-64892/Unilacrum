// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CurveData = Unilacrum.Wire.Animation.Types.AnimatorCurve;

namespace Unilacrum
{
    public enum CurveWrap { PingPong, Loop, ClampForever, Default, Once }

    [Flags]
    public enum CurveWeights { None = 0, In = 1, Out = 2, Both = In | Out }

    public readonly struct AnimatorKey
    {
        public double Time { get; }
        public float Value { get; }
        public float InSlope { get; }
        public float OutSlope { get; }
        public int TangentMode { get; }
        public CurveWeights Weights { get; }
        public float InWeight { get; }
        public float OutWeight { get; }

        public AnimatorKey(double time, float value, float inSlope, float outSlope, int tangentMode = 0,
            CurveWeights weights = CurveWeights.None, float inWeight = 0, float outWeight = 0)
        {
            // Infinite slopes represent stepped segments.
            if (!double.IsFinite(time) || Math.Abs(time) > float.MaxValue || !float.IsFinite(value) ||
                float.IsNaN(inSlope) || float.IsNaN(outSlope) || !float.IsFinite(inWeight) ||
                !float.IsFinite(outWeight) || (weights & ~CurveWeights.Both) != 0)
                throw new InvalidDataException("Invalid Animator key.");
            Time = time;
            Value = value;
            InSlope = inSlope;
            OutSlope = outSlope;
            TangentMode = tangentMode;
            Weights = weights;
            InWeight = inWeight;
            OutWeight = outWeight;
        }
    }

    /// <summary>A scalar property on a component under the imported animation root.</summary>
    public sealed class BoundCurve
    {
        public string Path { get; }
        public string ComponentType { get; }
        public AnimatorCurve Curve { get; }
        public bool Discrete { get; }

        public BoundCurve(string path, string componentType, AnimatorCurve curve, bool discrete = false)
        {
            if (path == null || string.IsNullOrWhiteSpace(componentType) || curve == null)
                throw new InvalidDataException("Invalid animation curve binding.");
            Path = path;
            ComponentType = componentType;
            Curve = curve;
            Discrete = discrete;
        }

        internal bool SharesCurve(SceneHumanMotion? motion) => ReferenceEquals(motion?.FindCurve(Curve.Name), Curve);

        internal Wire.Animation.Types.BoundCurve ToWire(SceneHumanMotion? motion)
        {
            var data = new Wire.Animation.Types.BoundCurve
            {
                Path = Path, ComponentType = ComponentType, Discrete = Discrete
            };
            if (SharesCurve(motion)) data.HumanCurve = Curve.Name;
            else data.Curve = Curve.ToWire();
            return data;
        }

        internal static BoundCurve FromWire(Wire.Animation.Types.BoundCurve data, SceneHumanMotion? motion)
        {
            if (data.HasHumanCurve == (data.Curve != null))
                throw new InvalidDataException("Expected exactly one bound curve source.");
            var curve = data.HasHumanCurve
                ? motion?.FindCurve(data.HumanCurve) ?? throw new InvalidDataException("Missing Humanoid source curve.")
                : AnimatorCurve.FromWire(data.Curve!);
            return new BoundCurve(data.Path, data.ComponentType, curve, data.Discrete);
        }
    }

    /// <summary>Scalar key curve. Times are clip-relative seconds.</summary>
    public sealed class AnimatorCurve
    {
        public string Name { get; }
        public IReadOnlyList<AnimatorKey> Keys { get; }
        public CurveWrap PreWrap { get; }
        public CurveWrap PostWrap { get; }

        public AnimatorCurve(string name, IEnumerable<AnimatorKey> keys,
            CurveWrap preWrap = CurveWrap.ClampForever, CurveWrap postWrap = CurveWrap.ClampForever)
        {
            if (name == null || !Enum.IsDefined(typeof(CurveWrap), preWrap) ||
                !Enum.IsDefined(typeof(CurveWrap), postWrap))
                throw new InvalidDataException("Invalid Animator curve.");
            Name = name;
            Keys = Array.AsReadOnly(keys.OrderBy(k => k.Time).ToArray());
            PreWrap = preWrap;
            PostWrap = postWrap;
        }

        /// <summary>Evaluates a scalar key curve in clip-relative seconds.</summary>
        public float Evaluate(double time)
        {
            if (!double.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
            if (Keys.Count == 0) return 0;
            var first = Keys[0];
            var last = Keys[Keys.Count - 1];
            double duration = last.Time - first.Time;
            if (duration == 0) return last.Value;
            if (time < first.Time || time > last.Time)
            {
                var mode = time < first.Time ? PreWrap : PostWrap;
                if (mode != CurveWrap.Loop && mode != CurveWrap.PingPong)
                    return time < first.Time ? first.Value : last.Value;
                double period = mode == CurveWrap.Loop ? duration : 2 * duration;
                double offset = (time - first.Time) % period;
                if (offset < 0) offset += period;
                time = first.Time + (offset > duration ? period - offset : offset);
            }
            if (time >= last.Time) return last.Value;
            int lo = 0, hi = Keys.Count - 1;
            while (hi - lo > 1)
            {
                int mid = lo + (hi - lo) / 2;
                if (Keys[mid].Time <= time) lo = mid;
                else hi = mid;
            }

            var a = Keys[lo];
            var b = Keys[hi];
            if (time == a.Time || float.IsInfinity(a.OutSlope) || float.IsInfinity(b.InSlope)) return a.Value;
            double span = b.Time - a.Time;
            double x = (time - a.Time) / span;
            double u = x, left = 1d / 3, right = 1d / 3;
            if ((a.Weights & CurveWeights.Out) != 0 || (b.Weights & CurveWeights.In) != 0)
            {
                if ((a.Weights & CurveWeights.Out) != 0) left = Math.Clamp(a.OutWeight, 0, 1);
                if ((b.Weights & CurveWeights.In) != 0) right = Math.Clamp(b.InWeight, 0, 1);
                // Weighted handles also displace the time coordinate of the cubic.
                double low = 0, high = 1;
                for (int i = 0; i < 40; i++)
                {
                    u = (low + high) / 2;
                    double t = Cubic(0, left, 1 - right, 1, u);
                    if (t == x) break;
                    if (t < x) low = u;
                    else high = u;
                }
            }
            return (float)Cubic(a.Value, a.Value + left * span * a.OutSlope,
                b.Value - right * span * b.InSlope, b.Value, u);
        }

        private static double Cubic(double a, double b, double c, double d, double t)
        {
            double s = 1 - t;
            return s * s * s * a + 3 * s * s * t * b + 3 * s * t * t * c + t * t * t * d;
        }

        internal CurveData ToWire() => new CurveData
        {
            Name = Name, PreWrap = (int)PreWrap, PostWrap = (int)PostWrap,
            Keys = { Keys.Select(k => new CurveData.Types.Key
            {
                Time = k.Time, Value = k.Value, InSlope = k.InSlope, OutSlope = k.OutSlope,
                TangentMode = k.TangentMode, Weights = (int)k.Weights,
                InWeight = k.InWeight, OutWeight = k.OutWeight
            }) }
        };

        internal static AnimatorCurve FromWire(CurveData data) => new AnimatorCurve(data.Name,
            data.Keys.Select(k => new AnimatorKey(k.Time, k.Value, k.InSlope, k.OutSlope, k.TangentMode,
                (CurveWeights)k.Weights, k.InWeight, k.OutWeight)), (CurveWrap)data.PreWrap, (CurveWrap)data.PostWrap);
    }
}
