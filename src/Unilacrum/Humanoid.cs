// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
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
                snapshot.DefaultPose.Clear();
                snapshot.HasExtraRoot = false;
                snapshot.ClearGlobalScale();
                snapshot.ClearSkeletonHasParents();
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

        public SceneHumanoidAvatar CreateAvatar(string name, bool cullUpdateTransforms = false) =>
            CreateAvatar(name, cullUpdateTransforms, Data.HasExtraRoot, Data.HasGlobalScale ? Data.GlobalScale : 1,
                Data.HasSkeletonHasParents ? Data.SkeletonHasParents : null);

        public SceneHumanoidAvatar CreateAvatar(string name, bool cullUpdateTransforms, bool hasExtraRoot,
            float globalScale, bool? skeletonHasParents)
        {
            var rig = Data.Clone();
            rig.Name = name;
            rig.CullUpdateTransforms = cullUpdateTransforms;
            rig.HasExtraRoot = hasExtraRoot;
            if (globalScale != 1) rig.GlobalScale = globalScale;
            else rig.ClearGlobalScale();
            if (skeletonHasParents.HasValue) rig.SkeletonHasParents = skeletonHasParents.Value;
            else rig.ClearSkeletonHasParents();
            return new SceneHumanoidAvatar(rig);
        }

        internal static Vector3 Vector(RepeatedField<float> v) => v.Count == 3 && v.All(float.IsFinite)
            ? new Vector3(v[0], v[1], v[2]) : throw new InvalidDataException("Invalid humanoid vector.");
    }

    public sealed class SceneHumanoidAvatar : SceneHumanDescription
    {
        public string Name => Data.Name;
        public bool CullUpdateTransforms => Data.CullUpdateTransforms;
        public bool HasExtraRoot => Data.HasExtraRoot;
        public float GlobalScale => Data.HasGlobalScale ? Data.GlobalScale : 1;
        public bool SkeletonHasParents => Data.HasSkeletonHasParents ? Data.SkeletonHasParents : Skeleton.Any(b => b.ParentName.Length > 0);
        public IReadOnlyList<SceneSkeletonBone> DefaultPose { get; } = Array.Empty<SceneSkeletonBone>();
        internal bool HasModelSettings => DefaultPose.Count != 0 || HasExtraRoot || Data.HasGlobalScale || Data.HasSkeletonHasParents;

        /// <summary>Retain the model pose independently of any prefab Transform overrides.</summary>
        public SceneHumanoidAvatar WithModelPose(SceneDocument model)
        {
            var rig = Data.Clone();
            rig.DefaultPose.Clear();
            var nodes = ResolveSkeleton(model).Nodes;
            for (int i = 0; i < nodes.Length; i++)
            {
                var n = nodes[i];
                rig.DefaultPose.Add(new SceneSkeletonBone(Skeleton[i].Name, n.LocalPosition, n.LocalRotation,
                    n.LocalScale, Skeleton[i].ParentName).Data);
            }
            return new SceneHumanoidAvatar(rig);
        }

        /// <summary>Remove stale non-human subtrees from an importer description
        /// against the original model, before applying any prefab edits.</summary>
        public SceneHumanoidAvatar WithoutMissingBranches(SceneDocument model)
        {
            try { ResolveSkeleton(model); return this; }
            catch (InvalidDataException) { }
            var human = Human.Select(h => h.BoneName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var children = model.Nodes.ToLookup(node => node.ParentId);
            var ancestors = new Stack<(string Name, SceneNode? Node)>();
            ancestors.Push((Skeleton[0].Name, model.Roots.Single()));
            var missing = new List<int>();
            for (int i = 1; i < Skeleton.Count; i++)
            {
                var bone = Skeleton[i];
                if (bone.ParentName.Length == 0) return this;
                while (ancestors.Count > 0 && ancestors.Peek().Name != bone.ParentName) ancestors.Pop();
                if (ancestors.Count == 0) return this;
                var parent = ancestors.Peek().Node;
                var matches = parent == null ? null : children[parent.Id]
                    .Where(c => string.Equals(c.Name, bone.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (matches?.Length > 1) return this;
                var node = matches?.FirstOrDefault();
                if (node == null)
                {
                    // Never orphan or silently drop a mapped bone, even when
                    // only an unmapped ancestor has disappeared.
                    if (human.Contains(bone.Name)) return this;
                    missing.Add(i);
                }
                ancestors.Push((bone.Name, node));
            }
            if (missing.Count == 0) return this;
            var data = Data.Clone();
            for (int i = missing.Count - 1; i >= 0; i--)
            {
                data.Skeleton.RemoveAt(missing[i]);
                if (data.DefaultPose.Count != 0) data.DefaultPose.RemoveAt(missing[i]);
            }
            var result = new SceneHumanoidAvatar(data);
            try { result.ResolveSkeleton(model); }
            catch (InvalidDataException) { return this; }
            return result;
        }

        // ModelImporter skeletons are depth first. Prefab children can be reordered,
        // renamed at the root, or augmented with unrelated accessory transforms.
        public (SceneNode[] Nodes, int[] Parents, string[] Paths) ResolveSkeleton(SceneDocument scene) =>
            ResolveSkeletonAt(scene.Roots.Single());

        public (SceneNode[] Nodes, int[] Parents, string[] Paths) ResolveSkeletonAt(SceneNode root)
        {
            var scene = root.Scene;
            int n = Skeleton.Count;
            var nodes = new SceneNode[n];
            var parents = new int[n];
            var paths = new string[n];
            var children = scene.Nodes.ToLookup(x => (x.ParentId, x.Name));
            nodes[0] = root;
            parents[0] = -1;
            paths[0] = "";
            var used = new HashSet<string> { nodes[0].Id };

            // Keep walking the description in its original order if an accessory
            // was moved. Runtime paths and parent indices follow the model.
            var declaredParents = new int[n];
            declaredParents[0] = -1;
            var moved = new bool[n];

            // A case-only rename can leave an old accessory name in the importer.
            // Unity retains that description but hashes the actual Transform path.
            // Never guess a human bone, a branch, or an ambiguous sibling.
            SceneNode? RenamedLeaf(SceneSkeletonBone bone, SceneNode parent)
            {
                bool Same(string name) => string.Equals(name, bone.Name, StringComparison.OrdinalIgnoreCase);
                if (bone.ParentName.Length == 0 || Human.Any(h => Same(h.BoneName)) ||
                    Skeleton.Any(b => Same(b.ParentName)) || Skeleton.Count(b => Same(b.Name)) != 1 ||
                    Skeleton.Count(b => b.Name == bone.ParentName) > 1) return null;
                var candidates = scene.Nodes.Where(c => c.ParentId == parent.Id && Same(c.Name)).Take(2).ToArray();
                return candidates.Length == 1 && !scene.Nodes.Any(c => c.ParentId == candidates[0].Id) ? candidates[0] : null;
            }
            for (int i = 1; i < n; i++)
            {
                var bone = Skeleton[i];
                if (bone.Name.Contains('/')) throw new NotSupportedException("Ambiguous humanoid path.");
                int p = i - 1;
                for (; p >= 0; p = declaredParents[p])
                {
                    if (bone.ParentName.Length != 0 && bone.ParentName != Skeleton[p].Name &&
                        bone.ParentName != nodes[p].Name) continue;
                    var matches = children[(nodes[p].Id, bone.Name)].ToArray();
                    if (matches.Length > 1) throw new InvalidDataException("Duplicate sibling in humanoid skeleton.");
                    var match = matches.Length == 1 ? matches[0] : RenamedLeaf(bone, nodes[p]);
                    int actual = p;
                    if (match == null && bone.ParentName.Length != 0 &&
                        Skeleton.Count(b => b.Name == bone.Name) == 1 &&
                        Skeleton.Count(b => b.Name == bone.ParentName) == 1)
                    {
                        // A relocated accessory must have a unique exact name
                        // and an already resolved parent within this rig.
                        var candidates = scene.Nodes.Where(x => x.Name == bone.Name).Take(2).ToArray();
                        if (candidates.Length != 1) continue;
                        match = candidates[0];
                        actual = Array.FindIndex(nodes, 0, i, x => x.Id == match.ParentId);
                        if (actual < 0) continue;
                    }
                    if (match == null || !used.Add(match.Id)) continue;
                    moved[i] = actual != p || moved[p] || moved[actual];
                    if (moved[i] && Human.Any(h => string.Equals(h.BoneName, bone.Name, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException($"Moved humanoid skeleton entry affects mapped bone {i}.");
                    declaredParents[i] = p;
                    p = actual;
                    nodes[i] = match;
                    parents[i] = p;
                    paths[i] = p == 0 ? match.Name : paths[p] + "/" + match.Name;
                    break;
                }
                if (p < 0) throw new InvalidDataException($"Cannot resolve humanoid skeleton entry {i} in hierarchy.");
            }
            return (nodes, parents, paths);
        }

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
            if (!float.IsFinite(GlobalScale)) throw new InvalidDataException("Invalid humanoid global scale.");
            DefaultPose = Array.AsReadOnly(data.DefaultPose.Select(b => new SceneSkeletonBone(b)).ToArray());
            if (DefaultPose.Count != 0 && (DefaultPose.Count != Skeleton.Count ||
                DefaultPose.Where((b, i) => b.Name != Skeleton[i].Name || b.ParentName != Skeleton[i].ParentName).Any()))
                throw new InvalidDataException("Humanoid default pose does not match the skeleton.");
        }
    }
}
