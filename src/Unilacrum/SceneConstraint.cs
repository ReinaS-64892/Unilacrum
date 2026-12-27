// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Fields = Unilacrum.Wire.TransformConstraint.Types;

namespace Unilacrum
{
    public enum ConstraintKind { Position = 1, Rotation, Scale, Parent, Aim }
    [Flags]
    public enum ConstraintAxes { None = 0, X = 1, Y = 2, Z = 4, All = X | Y | Z }

    public enum ConstraintWorldUp { SceneUp, ObjectUp, ObjectRotationUp, Vector, None }

    public sealed class AimSettings
    {
        public Vector3 Direction { get; }
        public Vector3 Up { get; }
        public Vector3 WorldUp { get; }
        public ConstraintWorldUp WorldUpType { get; }
        public string WorldUpId { get; }

        public AimSettings(Vector3 direction, Vector3 up, Vector3 worldUp, ConstraintWorldUp worldUpType,
            string worldUpId = "")
        {
            if (!SceneConstraint.Finite(direction) || !SceneConstraint.Finite(up) || !SceneConstraint.Finite(worldUp) ||
                !Enum.IsDefined(typeof(ConstraintWorldUp), worldUpType) || worldUpId == null)
                throw new InvalidDataException("Invalid aim constraint.");
            Direction = direction;
            Up = up;
            WorldUp = worldUp;
            WorldUpType = worldUpType;
            WorldUpId = worldUpId;
        }
    }

    public sealed class ParentSettings
    {
        public ConstraintAxes RotationAxes { get; }
        public Vector3 RotationAtRest { get; }
        public IReadOnlyList<(Vector3 Translation, Vector3 Rotation)> Offsets { get; }

        public ParentSettings(ConstraintAxes rotationAxes, Vector3 rotationAtRest,
            IEnumerable<(Vector3 Translation, Vector3 Rotation)> offsets)
        {
            var items = offsets.ToArray();
            if ((rotationAxes & ~ConstraintAxes.All) != 0 || !SceneConstraint.Finite(rotationAtRest) ||
                items.Any(o => !SceneConstraint.Finite(o.Translation) || !SceneConstraint.Finite(o.Rotation)))
                throw new InvalidDataException("Invalid parent constraint.");
            RotationAxes = rotationAxes;
            RotationAtRest = rotationAtRest;
            Offsets = Array.AsReadOnly(items);
        }
    }

    public sealed class SceneConstraint
    {
        public ConstraintKind Kind { get; }
        public ConstraintAxes Axes { get; }
        public bool Active { get; }
        public float Weight { get; }
        public Vector3 AtRest { get; }
        public Vector3 Offset { get; }
        public IReadOnlyList<(string NodeId, float Weight)> Sources { get; }

        public ParentSettings? Parent { get; }
        public AimSettings? Aim { get; }

        internal static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

        public SceneConstraint(ConstraintKind kind, ConstraintAxes axes, bool active, float weight,
            Vector3 atRest, Vector3 offset, IEnumerable<(string NodeId, float Weight)> sources,
            ParentSettings? parent = null, AimSettings? aim = null)
        {
            var items = sources.ToArray();
            if (!Enum.IsDefined(typeof(ConstraintKind), kind) || (axes & ~ConstraintAxes.All) != 0 ||
                (kind == ConstraintKind.Parent) != (parent != null) || (kind == ConstraintKind.Aim) != (aim != null) ||
                (parent != null && (parent.Offsets.Count != items.Length || offset != Vector3.Zero)) ||
                !float.IsFinite(weight) || !Finite(atRest) || !Finite(offset) ||
                items.Any(s => string.IsNullOrWhiteSpace(s.NodeId) || !float.IsFinite(s.Weight)))
                throw new InvalidDataException("Invalid transform constraint.");
            Parent = parent;
            Aim = aim;
            Kind = kind;
            Axes = axes;
            Active = active;
            Weight = weight;
            AtRest = atRest;
            Offset = offset;
            Sources = Array.AsReadOnly(items);
        }

        internal static SceneConstraint FromWire(Wire.TransformConstraint data)
        {
            static Vector3 Read(IList<float> v) => v.Count == 3 ? new Vector3(v[0], v[1], v[2])
                : throw new InvalidDataException("Expected three constraint coordinates.");
            var parent = data.Parent is { } p ? new ParentSettings((ConstraintAxes)p.RotationAxes,
                Read(p.RotationAtRest), p.Offsets.Select(o => (Read(o.Translation), Read(o.Rotation)))) : null;
            var aim = data.Aim is { } a ? new AimSettings(Read(a.Direction), Read(a.Up), Read(a.WorldUp),
                (ConstraintWorldUp)a.WorldUpType, a.WorldUpId) : null;
            return new SceneConstraint((ConstraintKind)data.Kind, (ConstraintAxes)data.Axes, data.Active,
                data.Weight, Read(data.AtRest), Read(data.Offset), data.Sources.Select(s => (s.NodeId, s.Weight)),
                parent, aim);
        }

        internal Wire.TransformConstraint ToWire()
        {
            var data = new Wire.TransformConstraint
            {
                Kind = (int)Kind, Axes = (int)Axes, Active = Active, Weight = Weight,
                AtRest = { AtRest.X, AtRest.Y, AtRest.Z }, Offset = { Offset.X, Offset.Y, Offset.Z }
            };
            foreach (var source in Sources)
                data.Sources.Add(new Wire.TransformConstraint.Types.Source
                    { NodeId = source.NodeId, Weight = source.Weight });
            if (Parent is { } p)
            {
                var r = p.RotationAtRest;
                data.Parent = new Fields.Parent { RotationAxes = (int)p.RotationAxes, RotationAtRest = { r.X, r.Y, r.Z } };
                foreach (var (t, angles) in p.Offsets)
                    data.Parent.Offsets.Add(new Fields.Parent.Types.Offset
                        { Translation = { t.X, t.Y, t.Z }, Rotation = { angles.X, angles.Y, angles.Z } });
            }
            if (Aim is { } a)
                data.Aim = new Fields.Aim
                {
                    Direction = { a.Direction.X, a.Direction.Y, a.Direction.Z },
                    Up = { a.Up.X, a.Up.Y, a.Up.Z },
                    WorldUp = { a.WorldUp.X, a.WorldUp.Y, a.WorldUp.Z },
                    WorldUpType = (int)a.WorldUpType, WorldUpId = a.WorldUpId
                };
            return data;
        }
    }

    public sealed partial class SceneNode
    {
        public IReadOnlyList<SceneConstraint> Constraints { get; private set; } = Array.Empty<SceneConstraint>();

        public void SetConstraints(IEnumerable<SceneConstraint> constraints)
        {
            var items = constraints.ToArray();
            if (items.Any(c => c == null)) throw new InvalidDataException("Missing transform constraint.");
            Data.Constraints.Clear();
            Data.Constraints.AddRange(items.Select(c => c.ToWire()));
            Constraints = Array.AsReadOnly(items);
        }
    }
}
