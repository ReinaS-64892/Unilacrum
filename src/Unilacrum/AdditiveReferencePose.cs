// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;

namespace Unilacrum
{
    /// <summary>The reference used to calculate additive animation deltas.</summary>
    public sealed class AdditiveReferencePose
    {
        public double Frame { get; }
        public SceneAnimation Source { get; }
        public bool UsesPreview { get; }
        /// <summary>Editor time, relative to this clip or absolute for a take preview.</summary>
        public double Time { get; }
        /// <summary>Seconds relative to the first sample stored in Source.</summary>
        public double SampleTime { get; }

        internal AdditiveReferencePose(double frame, SceneAnimation clip, SceneAnimation? preview)
        {
            if (preview != null && (preview.AdditiveReference != null || preview.FrameRate != clip.FrameRate))
                throw new InvalidDataException("Expected a non-additive source take at the clip frame rate.");
            Frame = frame;
            UsesPreview = preview != null;
            Source = preview ?? clip;
            double absolute = frame / clip.FrameRate;
            Time = UsesPreview ? absolute : absolute - clip.StartTime;
            SampleTime = absolute - Source.StartTime;
            if (!double.IsFinite(frame) || !double.IsFinite(Time) || !double.IsFinite(SampleTime))
                throw new InvalidDataException("Invalid additive reference frame.");
        }
    }
}
