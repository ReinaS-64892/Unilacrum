// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unilacrum.Behaviours;

namespace Unilacrum
{
    public sealed partial class SceneDocument
    {
        public IEnumerable<SceneNode> Roots => nodes.Where(n => n.ParentId == null && n.PrefabParentFileId == 0);

        internal void Track(long id) => TrackId(id);
        partial void TrackId(long id);
        partial void Track(SceneNode node);

        private readonly Dictionary<(string, long), BehaviourSchema> scripts = new();

        private void IndexSchema(BehaviourSchema schema)
        {
            static bool Valid(BehaviourType type) => type != null && !string.IsNullOrWhiteSpace(type.Name) &&
                !string.IsNullOrWhiteSpace(type.Assembly) && type.Fields.All(f => f.Name.Length != 0);
            if (schema.Guid.Length != 32 || !schema.Guid.All(Uri.IsHexDigit) || schema.Guid.All(c => c == '0') ||
                schema.FileId == 0 || !Valid(schema.Component) || !schema.DataTypes.All(Valid) ||
                schema.DataTypes.GroupBy(t => (t.Assembly, t.Name)).Any(g => g.Count() > 1))
                throw new InvalidDataException("Invalid behaviour schema.");
            if (!scripts.TryAdd((schema.Guid.ToLowerInvariant(), schema.FileId), schema))
                throw new InvalidDataException("Duplicate script identity.");
        }
    }

    public sealed partial class SceneNode
    {
        public SceneDocument Scene { get; }
    }
}
