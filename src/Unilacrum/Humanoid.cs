using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Google.Protobuf.Collections;

namespace Unilacrum
{
    public sealed partial class SceneNode
    {
        /// <summary>External humanoid importer dependency. No local Avatar is created.</summary>
        public ResourceReference? HumanoidAvatarSource => Data.HumanoidAvatarSource is { } link
            ? ReadAvatarSource(link.Source ?? throw new InvalidDataException("Missing humanoid source.")) : null;

        public SceneHumanDescription? CopiedHumanDescription =>
            Data.HumanoidAvatarSource?.Description is { } description ? new SceneHumanDescription(description) : null;

        public void SetHumanoidAvatarSource(string guid, long fileId, int type = 3, SceneHumanDescription? description = null)
        {
            var source = new Wire.AvatarSource { Guid = guid, FileId = fileId, Type = type };
            ReadAvatarSource(source);
            var snapshot = description?.Data.Clone();
            if (snapshot != null)
            {
                snapshot.Name = "";
                snapshot.CullUpdateTransforms = false;
            }
            Data.HumanoidAvatarSource = new Wire.HumanoidSource { Source = source, Description = snapshot };
        }

        public void ClearHumanoidAvatarSource() => Data.HumanoidAvatarSource = null;

        public SceneHumanoidAvatar? HumanoidAvatar
        {
            get => Data.HumanoidAvatar is { } rig ? new SceneHumanoidAvatar(rig) : null;
            set => Data.HumanoidAvatar = value?.Data.Clone();
        }
    }

    public sealed class SceneHumanBone
    {
        internal Wire.HumanBone Data { get; }
        public string BoneName => Data.BoneName;
        public string HumanName => Data.HumanName;
        public bool UseDefaultValues => !Data.Modified;
        public Vector3 Min => SceneHumanDescription.Vector(Data.Min);
        public Vector3 Max => SceneHumanDescription.Vector(Data.Max);
        public Vector3 Center => SceneHumanDescription.Vector(Data.Center);
        public float AxisLength => Data.AxisLength;

        public SceneHumanBone(string boneName, string humanName, bool useDefaultValues = true,
            Vector3 min = default, Vector3 max = default, Vector3 center = default, float axisLength = 0)
            : this(new Wire.HumanBone {
                BoneName = boneName, HumanName = humanName, Modified = !useDefaultValues,
                Min = { min.X, min.Y, min.Z }, Max = { max.X, max.Y, max.Z },
                Center = { center.X, center.Y, center.Z }, AxisLength = axisLength }) { }

        internal SceneHumanBone(Wire.HumanBone data)
        {
            Data = data;
            if (BoneName.Length == 0 || HumanName.Length == 0 || !float.IsFinite(AxisLength))
                throw new InvalidDataException("Invalid humanoid bone.");
            _ = Min;
            _ = Max;
            _ = Center;
        }
    }

    public sealed class SceneSkeletonBone
    {
        internal Wire.SkeletonBone Data { get; }
        public string Name => Data.Name;
        public string ParentName => Data.ParentName;
        public Vector3 Position => SceneHumanDescription.Vector(Data.Position);
        public Quaternion Rotation => new Quaternion(Data.Rotation[0], Data.Rotation[1], Data.Rotation[2], Data.Rotation[3]);
        public Vector3 Scale => SceneHumanDescription.Vector(Data.Scale);

        public SceneSkeletonBone(string name, Vector3 position, Quaternion rotation, Vector3 scale, string parentName = "")
            : this(new Wire.SkeletonBone {
                Name = name, ParentName = parentName, Position = { position.X, position.Y, position.Z },
                Rotation = { rotation.X, rotation.Y, rotation.Z, rotation.W }, Scale = { scale.X, scale.Y, scale.Z } }) { }

        internal SceneSkeletonBone(Wire.SkeletonBone data)
        {
            Data = data;
            if (Name.Length == 0 || data.Rotation.Count != 4 || !data.Rotation.All(float.IsFinite) ||
                Math.Abs(Rotation.LengthSquared() - 1) > .001f)
                throw new InvalidDataException("Invalid humanoid skeleton bone.");
            _ = Position;
            _ = Scale;
        }
    }

    public class SceneHumanDescription
    {
        internal Wire.HumanoidAvatar Data { get; }
        public IReadOnlyList<SceneHumanBone> Human { get; }
        public IReadOnlyList<SceneSkeletonBone> Skeleton { get; }
        public float ArmTwist => Data.ArmTwist;
        public float ForeArmTwist => Data.ForeArmTwist;
        public float UpperLegTwist => Data.UpperLegTwist;
        public float LegTwist => Data.LegTwist;
        public float ArmStretch => Data.ArmStretch;
        public float LegStretch => Data.LegStretch;
        public float FeetSpacing => Data.FeetSpacing;
        public bool TranslationDoF => Data.TranslationDof;

        public SceneHumanDescription(IEnumerable<SceneHumanBone> human, IEnumerable<SceneSkeletonBone> skeleton,
            float armTwist = .5f, float foreArmTwist = .5f, float upperLegTwist = .5f, float legTwist = .5f,
            float armStretch = .05f, float legStretch = .05f, float feetSpacing = 0,
            bool translationDoF = false)
            : this(new Wire.HumanoidAvatar {
                Human = { human.Select(b => b.Data) }, Skeleton = { skeleton.Select(b => b.Data) },
                ArmTwist = armTwist, ForeArmTwist = foreArmTwist, UpperLegTwist = upperLegTwist,
                LegTwist = legTwist, ArmStretch = armStretch, LegStretch = legStretch, FeetSpacing = feetSpacing,
                TranslationDof = translationDoF }) { }

        internal SceneHumanDescription(Wire.HumanoidAvatar data)
        {
            Data = data;
            Human = Array.AsReadOnly(data.Human.Select(b => new SceneHumanBone(b)).ToArray());
            Skeleton = Array.AsReadOnly(data.Skeleton.Select(b => new SceneSkeletonBone(b)).ToArray());
            if (Human.Count == 0 || Skeleton.Count == 0 ||
                Human.Select(b => b.HumanName).Distinct().Count() != Human.Count ||
                Human.Select(b => b.BoneName).Distinct().Count() != Human.Count ||
                !new[] { ArmTwist, ForeArmTwist, UpperLegTwist, LegTwist, ArmStretch, LegStretch, FeetSpacing }.All(float.IsFinite))
                throw new InvalidDataException("Invalid humanoid description.");
        }

        public SceneHumanoidAvatar CreateAvatar(string name, bool cullUpdateTransforms = false)
        {
            var rig = Data.Clone();
            rig.Name = name;
            rig.CullUpdateTransforms = cullUpdateTransforms;
            return new SceneHumanoidAvatar(rig);
        }

        internal static Vector3 Vector(RepeatedField<float> v) => v.Count == 3 && v.All(float.IsFinite)
            ? new Vector3(v[0], v[1], v[2]) : throw new InvalidDataException("Invalid humanoid vector.");
    }

    public sealed class SceneHumanoidAvatar : SceneHumanDescription
    {
        public string Name => Data.Name;
        public bool CullUpdateTransforms => Data.CullUpdateTransforms;

        public SceneHumanoidAvatar(string name, IEnumerable<SceneHumanBone> human, IEnumerable<SceneSkeletonBone> skeleton,
            float armTwist = .5f, float foreArmTwist = .5f, float upperLegTwist = .5f, float legTwist = .5f,
            float armStretch = .05f, float legStretch = .05f, float feetSpacing = 0,
            bool translationDoF = false, bool cullUpdateTransforms = false)
            : base(human, skeleton, armTwist, foreArmTwist, upperLegTwist, legTwist,
                armStretch, legStretch, feetSpacing, translationDoF)
        {
            if (string.IsNullOrEmpty(name)) throw new InvalidDataException("Missing humanoid avatar name.");
            Data.Name = name;
            Data.CullUpdateTransforms = cullUpdateTransforms;
        }

        internal SceneHumanoidAvatar(Wire.HumanoidAvatar data) : base(data)
        {
            if (Name.Length == 0) throw new InvalidDataException("Missing humanoid avatar name.");
        }
    }
}
