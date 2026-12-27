// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.Numerics;

namespace Unilacrum
{
    public enum SceneLightKind { Point, Directional, Spot, Rectangle }

    public sealed class SceneLight
    {
        public SceneLightKind Kind { get; }
        public Vector3 Color { get; }
        public float Intensity { get; }
        public float Range { get; }
        public float SpotAngle { get; }
        // Unity limits the initial inner cone to the imported outer angle.
        public float InnerSpotAngle => Math.Min(21.80208f, SpotAngle);
        public bool HardShadows { get; }

        public SceneLight(SceneLightKind kind, Vector3 color, float intensity, float range, float spotAngle, bool hardShadows)
        {
            if (!Enum.IsDefined(typeof(SceneLightKind), kind) || !float.IsFinite(color.X) ||
                !float.IsFinite(color.Y) || !float.IsFinite(color.Z) || !float.IsFinite(intensity) ||
                !float.IsFinite(range) || range <= 0 || !(spotAngle > 0 && spotAngle < 180))
                throw new InvalidDataException("Invalid light parameters.");
            Kind = kind;
            Color = color;
            Intensity = intensity;
            Range = range;
            SpotAngle = spotAngle;
            HardShadows = hardShadows;
        }

        internal Wire.Light ToWire() => new Wire.Light
        {
            Kind = (uint)Kind, Red = Color.X, Green = Color.Y, Blue = Color.Z, Intensity = Intensity,
            Range = Range, SpotAngle = SpotAngle, HardShadows = HardShadows
        };
    }

    public sealed partial class SceneNode
    {
        public SceneLight? Light
        {
            get => Data.Light is { } l ? new SceneLight((SceneLightKind)l.Kind, new Vector3(l.Red, l.Green, l.Blue),
                l.Intensity, l.Range, l.SpotAngle, l.HardShadows) : null;
            set => Data.Light = value?.ToWire();
        }
    }
}
