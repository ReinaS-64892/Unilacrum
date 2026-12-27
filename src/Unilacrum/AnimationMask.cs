// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MaskData = Unilacrum.Wire.Animation.Types.Mask;

namespace Unilacrum
{
    public enum AnimationMaskMode { CreateFromThisModel = 0, CopyFromOther = 1, None = 3 }

    public sealed class SceneAnimationMask
    {
        public const int BodyPartCount = 13;
        public AnimationMaskMode Mode { get; }
        public IReadOnlyList<bool> Body { get; }
        public IReadOnlyList<(string Path, float Weight)> Transforms { get; }
        public ResourceReference? Source { get; }

        public SceneAnimationMask(AnimationMaskMode mode, IEnumerable<bool> body,
            IEnumerable<(string Path, float Weight)> transforms, long sourceFileId = 0,
            string? sourceGuid = null, int sourceType = 2)
        {
            Mode = mode;
            Body = Array.AsReadOnly(body.ToArray());
            Transforms = Array.AsReadOnly(transforms.ToArray());
            if (!Enum.IsDefined(typeof(AnimationMaskMode), mode) || Body.Count != BodyPartCount ||
                Transforms.Any(t => t.Path == null || !float.IsFinite(t.Weight)) ||
                sourceType < 0 || (sourceFileId == 0 && sourceGuid != null))
                throw new InvalidDataException("Invalid animation mask.");
            if (sourceFileId != 0)
                Source = new ResourceReference(ComponentValue.Reference(sourceFileId, sourceGuid, sourceType));
        }

        internal MaskData ToWire() => new MaskData
        {
            Mode = (int)Mode, Body = { Body },
            Transforms = { Transforms.Select(t => new MaskData.Types.Entry { Path = t.Path, Weight = t.Weight }) },
            SourceFileId = Source?.FileId ?? 0, SourceGuid = Source?.Guid ?? "", SourceType = Source?.Type ?? 0
        };

        internal static SceneAnimationMask FromWire(MaskData data) =>
            new SceneAnimationMask((AnimationMaskMode)data.Mode, data.Body,
                data.Transforms.Select(t => (t.Path, t.Weight)), data.SourceFileId,
                data.SourceGuid.Length == 0 ? null : data.SourceGuid, data.SourceType);
    }
}
