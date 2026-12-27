// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Unilacrum
{
    public sealed class SceneLod
    {
        public float ScreenRelativeTransitionHeight { get; }
        public IReadOnlyList<string> RendererIds { get; }

        public SceneLod(float screenRelativeTransitionHeight, IEnumerable<string> rendererIds)
        {
            if (!float.IsFinite(screenRelativeTransitionHeight))
                throw new InvalidDataException("Invalid LOD transition height.");
            ScreenRelativeTransitionHeight = screenRelativeTransitionHeight;
            var ids = rendererIds.ToArray();
            if (ids.Length == 0 || ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct().Count() != ids.Length)
                throw new InvalidDataException("Expected distinct renderer node IDs for an LOD.");
            RendererIds = Array.AsReadOnly(ids);
        }
    }

    public sealed partial class SceneNode
    {
        public IReadOnlyList<SceneLod> Lods { get; private set; } = Array.Empty<SceneLod>();

        public void SetLods(IEnumerable<SceneLod> levels)
        {
            var values = levels.ToArray();
            if (values.Length > 8 || values.Any(level => level == null))
                throw new InvalidDataException("Expected at most eight LOD levels.");
            Data.Lods.Clear();
            foreach (var level in values)
            {
                var data = new Wire.Lod { Height = level.ScreenRelativeTransitionHeight };
                data.RendererIds.AddRange(level.RendererIds);
                Data.Lods.Add(data);
            }
            Lods = Array.AsReadOnly(values);
        }
    }
}
