using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CurveData = Unilacrum.Wire.Animation.Types.AnimatorCurve;

namespace Unilacrum
{
    public enum CurveWrap { PingPong, Loop, ClampForever }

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

    /// <summary>Float curve bound to an Animator parameter on the model root. Times are clip-relative seconds.</summary>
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
