// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;
using static Unilacrum.AssetBundle.TypeTree;

namespace Unilacrum.AssetBundle
{
    internal sealed partial class ComponentLayout
    {
        // Native Unity constraints can remain on a build that did not convert
        // them to VRC constraints. SceneConstraint and SceneLookAt use the same layout.
        static ComponentLayout NativeConstraint(string kind, int classId)
        {
            var fields = new List<Field> {
                new Field("UInt8", "m_Enabled", 1, Align | 0x101, source: "bool"), Float("m_Weight")
            };
            void Axes(string property)
            {
                fields.Add(Bool("m_Affect" + property + "X", 0));
                fields.Add(Bool("m_Affect" + property + "Y", 0));
                fields.Add(Bool("m_Affect" + property + "Z", 0));
            }
            if (kind == "Parent")
            {
                fields.Add(V3("m_TranslationAtRest"));
                fields.Add(V3("m_RotationAtRest"));
                fields.Add(List("m_TranslationOffsets", V3("data")));
                fields.Add(List("m_RotationOffsets", V3("data")));
                Axes("Translation");
                Axes("Rotation");
            }
            else
            {
                string property = kind switch { "Position" => "Translation", "Scale" => "Scale", _ => "Rotation" };
                fields.Add(V3("m_" + property + "AtRest"));
                fields.Add(V3("m_" + property + "Offset"));
                if (kind == "LookAt")
                    fields.AddRange(new[] { Float("m_Roll"), Link("m_WorldUpObject", "Transform"), Bool("m_UseUpObject") });
                if (kind == "Aim")
                    fields.AddRange(new[] { V3("m_AimVector"), V3("m_UpVector"), V3("m_WorldUpVector"),
                        Link("m_WorldUpObject", "Transform"), Int("m_UpType") });
                if (kind != "LookAt") Axes(kind == "Scale" ? "Scaling" : property);
            }
            // All axis bits are consecutive bytes. Only m_Active ends the aligned block.
            fields.Add(Bool("m_Active"));
            fields.Add(List("m_Sources", Group("data", "ConstraintSource", Link("sourceTransform", "Transform"), Float("weight"))));
            return new ComponentLayout("UnityEngine.AnimationModule", "UnityEngine.Animations",
                kind + "Constraint", fields.ToArray(), classId, 2);
        }

        internal static ObjectSnapshot ConstraintSnapshot(SceneConstraint? constraint, SceneLookAt? lookAt, int index)
        {
            string kind = constraint?.Kind.ToString() ?? "LookAt";
            var layout = Layouts[kind + "Constraint"];
            var values = new List<SnapshotField>();
            void Scalar(string name, string type, object value) => values.Add(SnapshotField.Scalar(name, type, value));
            SnapshotField Vector(string name, Vector3 v) => SnapshotField.Group(name, "Vector3", new[] {
                SnapshotField.Scalar("x", "float", v.X), SnapshotField.Scalar("y", "float", v.Y),
                SnapshotField.Scalar("z", "float", v.Z)
            });
            void Axes(string property, ConstraintAxes axes)
            {
                foreach (var axis in new[] { ConstraintAxes.X, ConstraintAxes.Y, ConstraintAxes.Z })
                    Scalar("m_Affect" + property + axis, "bool", (axes & axis) != 0);
            }
            SnapshotField Source(string id, float weight) => SnapshotField.Group("data", "ConstraintSource", new[] {
                SnapshotField.Reference("sourceTransform", "PPtr<Transform>", id),
                SnapshotField.Scalar("weight", "float", weight)
            });
            Scalar("m_Enabled", "bool", true);
            Scalar("m_Weight", "float", constraint?.Weight ?? 1f);
            if (constraint?.Parent is { } parent)
            {
                values.Add(Vector("m_TranslationAtRest", constraint.AtRest));
                values.Add(Vector("m_RotationAtRest", parent.RotationAtRest));
                values.Add(SnapshotField.Group("m_TranslationOffsets", "vector",
                    parent.Offsets.Select(o => Vector("data", o.Translation)), "Vector3"));
                values.Add(SnapshotField.Group("m_RotationOffsets", "vector",
                    parent.Offsets.Select(o => Vector("data", o.Rotation)), "Vector3"));
                Axes("Translation", constraint.Axes);
                Axes("Rotation", parent.RotationAxes);
            }
            else
            {
                string property = kind switch { "Position" => "Translation", "Scale" => "Scale", _ => "Rotation" };
                values.Add(Vector("m_" + property + "AtRest", constraint?.AtRest ?? Vector3.Zero));
                values.Add(Vector("m_" + property + "Offset", constraint?.Offset ?? Vector3.Zero));
                if (lookAt != null)
                {
                    Scalar("m_Roll", "float", lookAt.Roll);
                    values.Add(SnapshotField.Reference("m_WorldUpObject", "PPtr<Transform>", lookAt.UpId));
                    Scalar("m_UseUpObject", "bool", lookAt.UpId.Length != 0);
                }
                if (constraint?.Aim is { } aim)
                {
                    values.Add(Vector("m_AimVector", aim.Direction));
                    values.Add(Vector("m_UpVector", aim.Up));
                    values.Add(Vector("m_WorldUpVector", aim.WorldUp));
                    values.Add(SnapshotField.Reference("m_WorldUpObject", "PPtr<Transform>", aim.WorldUpId));
                    Scalar("m_UpType", "int", (int)aim.WorldUpType);
                }
                if (constraint != null) Axes(kind == "Scale" ? "Scaling" : property, constraint.Axes);
            }
            Scalar("m_Active", "bool", constraint?.Active ?? true);
            values.Add(SnapshotField.Group("m_Sources", "vector", lookAt != null
                ? new[] { Source(lookAt.TargetId, 1) }
                : constraint!.Sources.Select(s => Source(s.NodeId, s.Weight)), "ConstraintSource"));
            return new ObjectSnapshot("Constraint." + index, layout.Identity.Name, values,
                layout.Identity.Namespace, layout.Identity.Assembly);
        }
    }
}
