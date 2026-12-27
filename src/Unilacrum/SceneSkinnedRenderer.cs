// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using RendererData = Unilacrum.Wire.Deformation.Types.SkinnedRenderer;

namespace Unilacrum
{
    public readonly struct SceneBounds
    {
        public Vector3 Center { get; }
        public Vector3 Extents { get; }

        public SceneBounds(Vector3 center, Vector3 extents)
        {
            if (!Finite(center) || !Finite(extents) || extents.X < 0 || extents.Y < 0 || extents.Z < 0)
                throw new InvalidDataException("Expected finite bounds with non-negative extents.");
            Center = center;
            Extents = extents;
        }

        private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

        internal float[] ToWire() => new[] { Center.X, Center.Y, Center.Z, Extents.X, Extents.Y, Extents.Z };

        internal static SceneBounds FromWire(IReadOnlyList<float> values)
        {
            if (values.Count != 6) throw new InvalidDataException("Invalid bounds dimensions.");
            return new SceneBounds(new Vector3(values[0], values[1], values[2]),
                new Vector3(values[3], values[4], values[5]));
        }
    }

    public enum SceneSkinQuality { Auto = 0, Bone1 = 1, Bone2 = 2, Bone4 = 4 }

    public sealed class SceneSkinnedRenderer
    {
        public SceneBounds MeshBounds { get; }
        public SceneBounds LocalBounds { get; }
        public bool UpdateWhenOffscreen { get; }
        public bool SkinnedMotionVectors { get; }
        public SceneSkinQuality Quality { get; }

        public SceneSkinnedRenderer(SceneBounds meshBounds, SceneBounds localBounds, bool updateWhenOffscreen,
            bool skinnedMotionVectors = true, SceneSkinQuality quality = SceneSkinQuality.Auto)
        {
            if (!Enum.IsDefined(typeof(SceneSkinQuality), quality)) throw new InvalidDataException("Invalid skin quality.");
            MeshBounds = meshBounds;
            LocalBounds = localBounds;
            UpdateWhenOffscreen = updateWhenOffscreen;
            SkinnedMotionVectors = skinnedMotionVectors;
            Quality = quality;
        }

        internal RendererData ToWire() => new RendererData
        {
            MeshBounds = { MeshBounds.ToWire() }, LocalBounds = { LocalBounds.ToWire() },
            UpdateWhenOffscreen = UpdateWhenOffscreen, SkinnedMotionVectors = SkinnedMotionVectors,
            Quality = (int)Quality
        };

        internal static SceneSkinnedRenderer FromWire(RendererData data) =>
            new SceneSkinnedRenderer(SceneBounds.FromWire(data.MeshBounds), SceneBounds.FromWire(data.LocalBounds),
                data.UpdateWhenOffscreen, data.SkinnedMotionVectors, (SceneSkinQuality)data.Quality);
    }
}
