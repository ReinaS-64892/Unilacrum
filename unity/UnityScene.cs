// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Unity.Collections;
using N = System.Numerics;
using Anim = UnityEngine.Animations;

namespace Unilacrum.Unity
{
    public enum LossPolicy { Strict, AllowLoss }

    public sealed class ExportResult : IDisposable
    {
        public IReadOnlyList<GameObject> Roots { get; }
        public IReadOnlyDictionary<string, GameObject> IdMap { get; }
        public IReadOnlyList<SceneAnimation> Animations { get; }

        private MaterialPropertyBlock materialBlock;
        private readonly Dictionary<string, Mesh> meshes = new();
        private readonly List<UnityEngine.Object> avatars = new();

        private readonly Dictionary<Animation, SceneLegacyPlayer> legacyPlayers = new();

        internal void AddLegacyPlayer(GameObject owner, SceneLegacyPlayer settings)
        {
            var player = owner.AddComponent<Animation>();
            player.playAutomatically = true;
            player.cullingType = settings.BasedOnRenderers
                ? AnimationCullingType.BasedOnRenderers : AnimationCullingType.AlwaysAnimate;
            legacyPlayers.Add(player, settings);
        }

        /// <summary>Bind caller-owned clips in SceneDocument.Animations order, including same-name clips on different nodes.</summary>
        public void BindLegacyClips(IReadOnlyList<AnimationClip> clips)
        {
            if (disposed) throw new ObjectDisposedException(nameof(ExportResult));
            if (clips == null || clips.Count != Animations.Count)
                throw new ArgumentException("Expected one entry per scene animation.", nameof(clips));
            foreach (var pair in legacyPlayers)
            {
                if (!pair.Key || pair.Key.GetClipCount() != 0)
                    throw new InvalidOperationException("Expected an empty Legacy player.");
                foreach (int i in pair.Value.Clips)
                    if (!clips[i] || !clips[i].legacy || clips[i].name != Animations[i].Name)
                        throw new ArgumentException($"Invalid Legacy clip at index {i}.", nameof(clips));
            }
            foreach (var pair in legacyPlayers)
            {
                var indices = pair.Value.Clips;
                foreach (int i in indices) pair.Key.AddClip(clips[i], clips[i].name);
                if (indices.Count != 0) pair.Key.clip = clips[indices[0]];
            }
        }

        internal void AttachHumanoid(GameObject root, SceneHumanoidAvatar rig)
        {
            static Vector3 V(N.Vector3 v) => new Vector3(v.X, v.Y, v.Z);
            var description = new HumanDescription
            {
                human = rig.Human.Select(b => new HumanBone
                {
                    humanName = b.HumanName, boneName = b.BoneName,
                    limit = new HumanLimit { useDefaultValues = b.UseDefaultValues, min = V(b.Min),
                        max = V(b.Max), center = V(b.Center), axisLength = b.AxisLength }
                }).ToArray(),
                skeleton = rig.Skeleton.Select(b => new SkeletonBone
                {
                    name = b.Name, position = V(b.Position), scale = V(b.Scale),
                    rotation = new Quaternion(b.Rotation.X, b.Rotation.Y, b.Rotation.Z, b.Rotation.W)
                }).ToArray(),
                upperArmTwist = rig.ArmTwist, lowerArmTwist = rig.ForeArmTwist,
                upperLegTwist = rig.UpperLegTwist, lowerLegTwist = rig.LegTwist,
                armStretch = rig.ArmStretch, legStretch = rig.LegStretch, feetSpacing = rig.FeetSpacing,
                hasTranslationDoF = rig.TranslationDoF
            };
            var avatar = AvatarBuilder.BuildHumanAvatar(root, description);
            if (!avatar) throw new InvalidOperationException($"Cannot build avatar '{rig.Name}'.");
            avatars.Add(avatar);
            if (!avatar.isValid || !avatar.isHuman)
                throw new InvalidOperationException($"Invalid humanoid avatar '{rig.Name}'.");
            avatar.name = rig.Name;
            var animator = root.AddComponent<Animator>();
            animator.avatar = avatar;
            animator.applyRootMotion = true;
            animator.cullingMode = rig.CullUpdateTransforms
                ? AnimatorCullingMode.CullUpdateTransforms : AnimatorCullingMode.AlwaysAnimate;
        }

        internal void AttachAvatar(GameObject root, SceneGenericAvatar rig)
        {
            var avatar = AvatarBuilder.BuildGenericAvatar(root, rig.RootMotionTransform);
            if (!avatar) throw new InvalidOperationException($"Cannot build avatar '{rig.Name}'.");
            avatars.Add(avatar);
            if (!avatar.isValid || avatar.isHuman)
                throw new InvalidOperationException($"Invalid generic avatar '{rig.Name}'.");
            avatar.name = rig.Name;
            var animator = root.AddComponent<Animator>();
            animator.avatar = avatar;
            animator.applyRootMotion = rig.RootMotionTransform.Length != 0;
            animator.cullingMode = rig.CullUpdateTransforms
                ? AnimatorCullingMode.CullUpdateTransforms : AnimatorCullingMode.AlwaysAnimate;
        }

        private readonly List<Mesh> deformedMeshes = new();
        private readonly List<Mesh> discardAfterSetup = new();

        internal void FinishMeshes()
        {
            // Cloning, skin data and collider creation require CPU access during setup.
            foreach (var mesh in discardAfterSetup) mesh.UploadMeshData(true);
            discardAfterSetup.Clear();
        }
        private readonly Dictionary<string, Material> materials = new();
        private bool disposed;

        /// <summary>Construct event data without sending messages or taking ownership of referenced objects.</summary>
        public AnimationEvent[] CreateAnimationEvents(SceneAnimation clip)
        {
            if (disposed) throw new ObjectDisposedException(nameof(ExportResult));
            return UnityScene.CreateAnimationEvents(clip, ResolveResource);
        }

        private readonly Dictionary<string, Pose> motionOrigins = new();

        internal void CaptureMotionOrigins()
        {
            foreach (var clip in Animations)
                if (clip.Motion is { Root: { } } motion && !motionOrigins.ContainsKey(motion.RootId))
                {
                    var root = IdMap[motion.RootId].transform;
                    motionOrigins.Add(motion.RootId, new Pose(root.localPosition, root.localRotation));
                }
        }

        internal static Pose Compose(Pose a, Pose b) =>
            new Pose(a.position + a.rotation * b.position, (a.rotation * b.rotation).normalized);

        private static Pose Invert(Pose pose)
        {
            var inverse = Quaternion.Inverse(pose.rotation);
            return new Pose(inverse * -pose.position, inverse);
        }

        // Compose whole cycles by squaring so a seek never iterates over elapsed frames.
        internal static Pose Repeat(Pose delta, long count)
        {
            if (count < 0) delta = Invert(delta);
            var result = Pose.identity;
            for (long n = Math.Abs(count); n > 0; n >>= 1)
            {
                if ((n & 1) != 0) result = Compose(result, delta);
                if (n > 1) delta = Compose(delta, delta);
            }
            return result;
        }

        private static Pose ProjectRoot(SceneAnimation clip, double time)
        {
            var motion = clip.Motion;
            var rootTrack = motion.Root;
            var pose = clip.Sample(motion.Node ?? rootTrack, time);
            var p = pose.Position;
            var q = pose.Rotation;
            var position = new Vector3(p.X, p.Y, p.Z);
            var heading = new Quaternion(q.X, q.Y, q.Z, q.W);
            if (motion.Node == null)
            {
                // Project heading only. Bake Into Pose holds the selected axes at the clip start.
                Quaternion Heading(N.Quaternion value)
                {
                    // Extract the twist around Y even when the forward axis points vertically.
                    var twist = new Quaternion(0, value.Y, 0, value.W);
                    return Quaternion.Dot(twist, twist) < 1e-10f ? Quaternion.identity : twist.normalized;
                }
                var settings = clip.RootSettings;
                var first = rootTrack.Samples[0];
                var start = new Vector3(first.Position.X, first.Position.Y, first.Position.Z);
                if (settings.LockRootPositionXZ) (position.x, position.z) = (start.x, start.z);
                if (settings.LockRootHeightY) position.y = start.y;
                if (settings.KeepOriginalPositionXZ) (position.x, position.z) = (position.x - start.x, position.z - start.z);
                if (settings.KeepOriginalPositionY) position.y -= start.y;
                position.y += settings.HeightOffset;
                heading = Heading(settings.LockRootRotation ? first.Rotation : q);
                if (settings.KeepOriginalOrientation) heading = Quaternion.Inverse(Heading(first.Rotation)) * heading;
                heading = Quaternion.AngleAxis(settings.RotationOffset, Vector3.up) * heading;
            }
            return new Pose(position, heading);
        }

        /// <summary>Applies the configured additive reference without evaluating an animation layer.</summary>
        public void SampleAdditiveReference(SceneAnimation clip)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));
            var reference = clip.AdditiveReference ??
                throw new InvalidOperationException("The clip has no explicit additive reference.");
            SampleAnimation(reference.Source, reference.SampleTime);
        }

        /// <summary>Samples an absolute time like AnimationClip.SampleAnimation, clamped to the clip.</summary>
        public void SampleAnimation(SceneAnimation clip, double time) => SamplePose(clip, time, false);

        /// <summary>Seeks a single clip from its exported pose, including loops and cumulative root motion.</summary>
        public void SamplePlayback(SceneAnimation clip, double elapsed) => SamplePose(clip, elapsed, true);

        private void SamplePose(SceneAnimation clip, double time, bool playback)
        {
            if (disposed) throw new ObjectDisposedException(nameof(ExportResult));
            if (clip == null) throw new ArgumentNullException(nameof(clip));
            if (!double.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
            long cycles = 0;
            if (playback) (time, cycles) = clip.PlaybackTime(time);
            bool blend = playback && !clip.Legacy && clip.LoopTime && clip.LoopPose && clip.Duration > 0;
            float fraction = blend ? (float)(time / clip.Duration) : 0;
            float Correct(float value, IReadOnlyList<float> samples) =>
                blend ? value + fraction * (samples[0] - samples[samples.Count - 1]) : value;

            GameObject Resolve(string id)
            {
                if (IdMap.TryGetValue(id, out var obj) && obj) return obj;
                throw new InvalidOperationException($"Animation target '{id}' is missing from the exported scene.");
            }

            Transform root = null, bone = null;
            var current = Pose.identity;
            var start = Pose.identity;
            var end = Pose.identity;
            if (clip.Motion is { Root: { } rootTrack } motion)
            {
                root = Resolve(motion.RootId).transform;
                bone = Resolve(rootTrack.NodeId).transform;
                if (!bone.IsChildOf(root)) throw new InvalidOperationException("Motion bone is outside its model.");
                current = ProjectRoot(clip, time);
                if (playback)
                {
                    start = ProjectRoot(clip, 0);
                    end = ProjectRoot(clip, clip.Duration);
                }
            }

            var transforms = new List<(Transform Target, Vector3 Position, Quaternion Rotation, Vector3 Scale)>();
            foreach (var track in clip.Transforms)
            {
                var target = Resolve(track.NodeId).transform;
                if (root && target != bone && bone.IsChildOf(target) && target.IsChildOf(root)) continue;
                Pose Local(SceneTransformSample sample, Pose projected)
                {
                    var p = sample.Position;
                    var q = sample.Rotation;
                    var local = new Pose(new Vector3(p.X, p.Y, p.Z), new Quaternion(q.X, q.Y, q.Z, q.W));
                    return target == bone ? Compose(Invert(projected), local) : local;
                }
                var sample = clip.Sample(track, time);
                var pose = Local(sample, current);
                var scale = sample.Scale;
                if (blend && fraction > 0)
                {
                    var first = track.Samples[0];
                    var last = track.Samples[track.Samples.Count - 1];
                    var a = Local(first, start);
                    var b = Local(last, end);
                    pose.position += fraction * (a.position - b.position);
                    scale += fraction * (first.Scale - last.Scale);
                    // The correction interpolates the vector part of the relative quaternion at fixed w.
                    var d = Quaternion.Inverse(b.rotation) * a.rotation;
                    var correction = new Quaternion(fraction * d.x, fraction * d.y, fraction * d.z, d.w);
                    pose.rotation = (pose.rotation * correction.normalized).normalized;
                }
                transforms.Add((target, pose.position, pose.rotation, new Vector3(scale.X, scale.Y, scale.Z)));
            }
            if (root)
            {
                if (playback)
                {
                    var origin = motionOrigins[clip.Motion.RootId];
                    var initial = ProjectRoot(clip, clip.PlaybackTime(0).Time);
                    var step = Compose(end, Invert(start));
                    var path = Compose(Repeat(step, cycles), current);
                    current = Compose(origin, Compose(Invert(initial), path));
                }
                transforms.Add((root, current.position, current.rotation, root.localScale));
            }

            var weights = new List<(SkinnedMeshRenderer Renderer, int Index, float Weight)>();
            foreach (var track in clip.EffectiveBlendShapes)
            {
                var renderer = Resolve(track.NodeId).GetComponent<SkinnedMeshRenderer>();
                var mesh = renderer ? renderer.sharedMesh : null;
                int index = mesh ? mesh.GetBlendShapeIndex(track.ShapeName) : -1;
                if (index < 0)
                    throw new InvalidOperationException($"Blend shape '{track.ShapeName}' is missing on animation target '{track.NodeId}'.");
                float value = Correct(clip.Sample(track, time), track.Samples);
                weights.Add((renderer, index, value));
            }

            var visibility = new List<(Renderer Target, bool Enabled)>();
            foreach (var track in clip.Visibility)
            {
                var renderer = Resolve(track.NodeId).GetComponent<Renderer>();
                if (!renderer) throw new InvalidOperationException($"Missing renderer on animation target '{track.NodeId}'.");
                visibility.Add((renderer, Correct(clip.Sample(track, time), track.Samples) != 0));
            }

            var channels = new List<(Component Target, AnimatedProperty Property, int Source, float Value)>();
            foreach (var track in clip.Properties)
            {
                var obj = Resolve(track.NodeId);
                // ModelImporter leaves these bindings on MeshRenderer even on
                // skinned nodes. Sampling such a clip doesn't change their block.
                if (track.MaterialSlot >= 0 && obj.GetComponent<SkinnedMeshRenderer>()) continue;
                Component target = track.MaterialSlot >= 0 ? (Component)obj.GetComponent<MeshRenderer>()
                    : track.ConstraintIndex >= 0 ? ConstraintTargets[(track.NodeId, track.ConstraintIndex)]
                    : track.Property == AnimatedProperty.LookAtRoll
                    ? (Component)obj.GetComponent<Anim.LookAtConstraint>()
                    : track.TargetsLight ? (Component)obj.GetComponent<Light>() : obj.GetComponent<Camera>();
                if (!target) throw new InvalidOperationException($"Missing {track.Property} target '{track.NodeId}'.");
                float value = Correct(clip.Sample(track, time), track.Samples);
                channels.Add((target, track.Property, track.SourceIndex, value));
            }

            foreach (var (target, position, rotation, scale) in transforms)
            {
                target.localPosition = position;
                target.localRotation = rotation;
                target.localScale = scale;
            }
            foreach (var (target, enabled) in visibility) target.enabled = enabled;
            foreach (var (component, property, source, value) in channels)
            {
                if (component is Renderer renderer)
                {
                    materialBlock ??= new MaterialPropertyBlock();
                    renderer.GetPropertyBlock(materialBlock);
                    bool emission = property >= AnimatedProperty.EmissionRed;
                    string key = emission ? "_EmissionColor" : "_Color";
                    var color = materialBlock.GetColor(key);
                    color[property - (emission ? AnimatedProperty.EmissionRed : AnimatedProperty.MaterialRed)] = value;
                    materialBlock.SetColor(key, color);
                    renderer.SetPropertyBlock(materialBlock);
                }
                else if (component is Anim.LookAtConstraint aim) aim.roll = value;
                else if (component is Anim.IConstraint constraint) ApplyConstraint(constraint, property, source, value);
                else if (component is Light light)
                {
                    switch (property)
                    {
                        case AnimatedProperty.LightIntensity: light.intensity = value; break;
                        case AnimatedProperty.LightRange: light.range = value; break;
                        case AnimatedProperty.LightSpotAngle: light.spotAngle = value; break;
                        default:
                            var color = light.color;
                            color[(int)property - (int)AnimatedProperty.LightRed] = value;
                            light.color = color;
                            break;
                    }
                }
                else
                {
                    var camera = (Camera)component;
                    switch (property)
                    {
                        case AnimatedProperty.CameraFieldOfView: camera.fieldOfView = value; break;
                        case AnimatedProperty.CameraOrthographicSize: camera.orthographicSize = value; break;
                        case AnimatedProperty.CameraFocalLength: camera.focalLength = value; break;
                        case AnimatedProperty.CameraFocusDistance: camera.focusDistance = value; break;
                        case AnimatedProperty.CameraSensorWidth:
                        case AnimatedProperty.CameraSensorHeight:
                            var sensor = camera.sensorSize;
                            if (property == AnimatedProperty.CameraSensorWidth) sensor.x = value;
                            else sensor.y = value;
                            camera.sensorSize = sensor;
                            break;
                        case AnimatedProperty.CameraShiftX: camera.lensShift = new Vector2(value, camera.lensShift.y); break;
                        case AnimatedProperty.CameraShiftY: camera.lensShift = new Vector2(camera.lensShift.x, value); break;
                        // Unity 6000.0 exposes these curves but SampleAnimation leaves the planes unchanged.
                        case AnimatedProperty.CameraNearClipCurve:
                        case AnimatedProperty.CameraFarClipCurve: break;
                    }
                }
            }
            foreach (var (renderer, index, weight) in weights) renderer.SetBlendShapeWeight(index, weight);
        }

        internal readonly Dictionary<(string, int), Component> ConstraintTargets = new();

        private static void ApplyConstraint(Anim.IConstraint constraint, AnimatedProperty property, int source, float value)
        {
            if (property == AnimatedProperty.ConstraintWeight)
            {
                constraint.weight = value;
                return;
            }
            if (property == AnimatedProperty.ConstraintSourceWeight)
            {
                var item = constraint.GetSource(source);
                item.weight = value;
                constraint.SetSource(source, item);
                return;
            }
            Vector3 Set(Vector3 vector)
            {
                vector[((int)property - (int)AnimatedProperty.TranslationOffsetX) % 3] = value;
                return vector;
            }
            switch (constraint)
            {
                case Anim.PositionConstraint p: p.translationOffset = Set(p.translationOffset); break;
                case Anim.RotationConstraint r: r.rotationOffset = Set(r.rotationOffset); break;
                case Anim.ScaleConstraint s: s.scaleOffset = Set(s.scaleOffset); break;
                case Anim.ParentConstraint parent:
                    if (property <= AnimatedProperty.TranslationOffsetZ)
                        parent.SetTranslationOffset(source, Set(parent.GetTranslationOffset(source)));
                    else parent.SetRotationOffset(source, Set(parent.GetRotationOffset(source)));
                    break;
                case Anim.AimConstraint a:
                    if (property <= AnimatedProperty.RotationOffsetZ) a.rotationOffset = Set(a.rotationOffset);
                    else if (property <= AnimatedProperty.AimVectorZ) a.aimVector = Set(a.aimVector);
                    else if (property <= AnimatedProperty.UpVectorZ) a.upVector = Set(a.upVector);
                    else a.worldUpVector = Set(a.worldUpVector);
                    break;
            }
        }

        internal void Attach(GameObject obj, SceneMesh source, IEnumerable<SceneMaterial> colors, Shader shader, bool enabled)
        {
            AttachStatic(obj, GetMesh(source), colors, shader, enabled);
        }

        private void AttachStatic(GameObject obj, Mesh mesh, IEnumerable<SceneMaterial> colors, Shader shader, bool enabled)
        {
            var slots = colors.Select(color => GetMaterial(color, shader)).ToArray();
            obj.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = obj.AddComponent<MeshRenderer>();
            renderer.enabled = enabled;
            renderer.sharedMaterials = slots;
        }

        internal void AttachSkinned(GameObject obj, SceneMesh source, IEnumerable<SceneMaterial> colors,
            Shader shader, SceneDeformation deformation, bool enabled, bool collider)
        {
            if (deformation.Frames.Any(frame => frame.NameOccurrence != 0))
                throw new NotSupportedException("Mesh.AddBlendShapeFrame cannot distinguish duplicate channel names. Use standalone bundle export.");
            var mesh = UnityEngine.Object.Instantiate(GetMesh(source));
            deformedMeshes.Add(mesh);
            if (!source.IsReadable) discardAfterSetup.Add(mesh);
            mesh.name = source.Name;
            if (deformation.Bones.Count != 0)
                mesh.bindposes = deformation.Bones.Select(bone => ToUnityMatrix(bone.BindPose)).ToArray();
            if (deformation.Influences.Count != 0)
            {
                var sizes = new byte[source.Vertices.Count];
                var weights = new BoneWeight1[deformation.Influences.Count];
                int cursor = 0;
                foreach (var influence in deformation.Influences.OrderBy(w => w.Vertex).ThenByDescending(w => w.Weight))
                {
                    if (sizes[influence.Vertex] == byte.MaxValue)
                        throw new NotSupportedException("Unity meshes support up to 255 influences per vertex.");
                    sizes[influence.Vertex]++;
                    weights[cursor++] = new BoneWeight1 { boneIndex = influence.Bone, weight = influence.Weight };
                }
                using var counts = new NativeArray<byte>(sizes, Allocator.Temp);
                using var values = new NativeArray<BoneWeight1>(weights, Allocator.Temp);
                mesh.SetBoneWeights(counts, values);
            }

            var shapeWeights = new List<float>();
            foreach (var shape in deformation.Frames.GroupBy(frame => frame.Name, StringComparer.Ordinal))
            {
                shapeWeights.Add(shape.First().Weight);
                foreach (var frame in shape.OrderBy(frame => frame.FrameWeight))
                {
                    var positions = ToUnityDeltas(frame.DeltaVertices) ?? new Vector3[source.Vertices.Count];
                    mesh.AddBlendShapeFrame(shape.Key, frame.FrameWeight, positions,
                        ToUnityDeltas(frame.DeltaNormals), ToUnityDeltas(frame.DeltaTangents));
                }
            }

            static Vector3 V(N.Vector3 v) => new Vector3(v.X, v.Y, v.Z);
            static Bounds Box(SceneBounds b) => new Bounds(V(b.Center), V(b.Extents) * 2);
            if (deformation.StaticMeshBounds is { } bounds)
            {
                mesh.bounds = Box(bounds);
                AttachStatic(obj, mesh, colors, shader, enabled);
                if (collider) obj.AddComponent<MeshCollider>().sharedMesh = mesh;
                return;
            }
            if (collider) obj.AddComponent<MeshCollider>().sharedMesh = mesh;
            var renderer = obj.AddComponent<SkinnedMeshRenderer>();
            renderer.enabled = enabled;
            renderer.sharedMesh = mesh;
            renderer.sharedMaterials = colors.Select(color => GetMaterial(color, shader)).ToArray();
            if (deformation.Bones.Count != 0)
            {
                renderer.bones = deformation.Bones.Select(bone => IdMap[bone.NodeId].transform).ToArray();
            }
            if (deformation.RootBoneId is { } root) renderer.rootBone = IdMap[root].transform;
            for (int i = 0; i < shapeWeights.Count; i++) renderer.SetBlendShapeWeight(i, shapeWeights[i]);
            if (deformation.Renderer is { } settings)
            {
                mesh.bounds = Box(settings.MeshBounds);
                renderer.quality = (SkinQuality)settings.Quality;
                renderer.skinnedMotionVectors = settings.SkinnedMotionVectors;
                renderer.updateWhenOffscreen = settings.UpdateWhenOffscreen;
                renderer.localBounds = Box(settings.LocalBounds);
            }
            else renderer.updateWhenOffscreen = true;
        }

        // The Unity constructor takes columns, so pass each row of the numerics matrix as a column.
        private static Matrix4x4 ToUnityMatrix(N.Matrix4x4 matrix) => new Matrix4x4(
            new Vector4(matrix.M11, matrix.M12, matrix.M13, matrix.M14),
            new Vector4(matrix.M21, matrix.M22, matrix.M23, matrix.M24),
            new Vector4(matrix.M31, matrix.M32, matrix.M33, matrix.M34),
            new Vector4(matrix.M41, matrix.M42, matrix.M43, matrix.M44));

        private static Vector3[] ToUnityDeltas(IReadOnlyList<N.Vector3> deltas) => deltas.Count == 0 ? null :
            deltas.Select(v => new Vector3(v.X, v.Y, v.Z)).ToArray();

        internal Mesh GetMesh(SceneMesh source)
        {
            if (!meshes.TryGetValue(source.Id, out var mesh))
            {
                mesh = new Mesh();
                meshes.Add(source.Id, mesh);
                mesh.name = source.Name;
                if (!source.IsReadable) discardAfterSetup.Add(mesh);
                if (source.Uses32BitIndices)
                    mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                var positions = new Vector3[source.Vertices.Count];
                for (int i = 0; i < positions.Length; i++)
                {
                    var v = source.Vertices[i];
                    positions[i] = new Vector3(v.X, v.Y, v.Z);
                }
                mesh.vertices = positions;
                var triangles = source.Triangles.ToArray();
                mesh.subMeshCount = source.SubMeshIndexCounts.Count;
                int start = 0;
                for (int i = 0; i < mesh.subMeshCount; i++)
                {
                    int count = source.SubMeshIndexCounts[i];
                    if (source.QuadSubMeshes.Contains(i))
                    {
                        var quads = new int[count / 6 * 4];
                        for (int j = start, k = 0; j < start + count; j += 6, k += 4)
                        {
                            Array.Copy(triangles, j, quads, k, 3);
                            quads[k + 3] = triangles[j + 5];
                        }
                        mesh.SetIndices(quads, MeshTopology.Quads, i, calculateBounds: false);
                    }
                    else if (count != 0) mesh.SetTriangles(triangles, start, count, i, calculateBounds: false);
                    start += count;
                }
                if (source.Normals.Count != 0)
                    mesh.normals = source.Normals.Select(v => new Vector3(v.X, v.Y, v.Z)).ToArray();
                else if (positions.Length != 0)
                    mesh.RecalculateNormals();
                if (source.Tangents.Count != 0)
                    mesh.tangents = source.Tangents.Select(v => new Vector4(v.X, v.Y, v.Z, v.W)).ToArray();
                if (source.Colors.Count != 0)
                    mesh.colors = source.Colors.Select(v => new Color(v.X, v.Y, v.Z, v.W)).ToArray();
                for (int channel = 0; channel < 8; channel++)
                {
                    var uvs = source.GetUVs(channel);
                    if (uvs.Count != 0)
                        mesh.SetUVs(channel, uvs.Select(v => new Vector2(v.X, v.Y)).ToArray());
                }
                mesh.RecalculateBounds();
            }
            return mesh;
        }

        internal Func<ResourceReference, UnityEngine.Object> ResolveResource { private get; set; }

        private readonly Dictionary<string, Texture2D> ownedTextures = new();
        internal void BindImage(Material material, SceneTextureBinding binding, SceneTexture image)
        {
            var m = binding.MaterialUVTransform;
            if ((!binding.IsNormalMap && binding.Property is not ("DiffuseColor" or "EmissiveColor")) || m.M12 != 0 || m.M21 != 0)
                throw new NotSupportedException("Provide a texture callback for custom texture connections or rotated UVs.");
            if (!ownedTextures.TryGetValue(image.Id, out var texture))
                ownedTextures.Add(image.Id, texture = UnityScene.CreateTexture(image));
            if (binding.IsNormalMap || binding.Property == "EmissiveColor")
            {
                string property = binding.IsNormalMap ? "_BumpMap" : "_EmissionMap";
                if (!material.HasProperty(property))
                    throw new NotSupportedException($"Shader requires {property}.");
                material.SetTexture(property, texture);
                material.SetTextureScale(property, new Vector2(m.M11, m.M22));
                material.SetTextureOffset(property, new Vector2(m.M31, m.M32));
                return;
            }
            material.mainTexture = texture;
            material.mainTextureScale = new Vector2(m.M11, m.M22);
            material.mainTextureOffset = new Vector2(m.M31, m.M32);
        }

        internal Action<Material, SceneTextureBinding> BindTexture { private get; set; }

        private Material GetMaterial(SceneMaterial color, Shader shader)
        {
            if (color.External is { } link)
            {
                if (ResolveResource?.Invoke(link) is Material borrowed && borrowed) return borrowed;
                throw new InvalidOperationException("Expected a resolved external material.");
            }
            if (!materials.TryGetValue(color.Id, out var material))
            {
                if (!shader && !UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline)
                    shader = Shader.Find(color.IsTransparent || color.EmissionColor != null || color.Smoothness.HasValue ? "Standard" : "Unlit/Color");
                if (!shader) throw new NotSupportedException("Supply a solid-color shader for this render pipeline.");
                material = new Material(shader);
                materials.Add(color.Id, material);
                material.name = color.Id;
                string property = material.HasProperty("_BaseColor") ? "_BaseColor" : "_Color";
                if (!material.HasProperty(property))
                    throw new NotSupportedException("Shader requires _BaseColor or _Color.");
                var rgb = color.BaseColor;
                material.SetColor(property, new Color(rgb.X, rgb.Y, rgb.Z, color.Opacity));
                if (color.NormalScale is float scale && material.HasProperty("_BumpScale"))
                {
                    material.SetFloat("_BumpScale", scale);
                    material.EnableKeyword("_NORMALMAP");
                }
                if (color.Smoothness is float smoothness)
                {
                    var gloss = material.HasProperty("_Smoothness") ? "_Smoothness" : "_Glossiness";
                    if (!material.HasProperty(gloss)) throw new NotSupportedException("Shader requires a smoothness property.");
                    material.SetFloat(gloss, smoothness);
                }
                if (color.EmissionColor is { } e)
                {
                    if (!material.HasProperty("_EmissionColor"))
                        throw new NotSupportedException("Shader requires _EmissionColor.");
                    material.SetColor("_EmissionColor", new Color(e.X, e.Y, e.Z, e.W));
                    if (color.EmitsLight) material.EnableKeyword("_EMISSION");
                    else material.DisableKeyword("_EMISSION");
                    material.globalIlluminationFlags = color.EmissionMode switch
                    {
                        SceneEmissionMode.Realtime => MaterialGlobalIlluminationFlags.RealtimeEmissive,
                        SceneEmissionMode.Baked => MaterialGlobalIlluminationFlags.BakedEmissive,
                        _ => MaterialGlobalIlluminationFlags.EmissiveIsBlack
                    };
                }
                if (color.IsTransparent && shader.name == "Standard")
                {
                    material.SetOverrideTag("RenderType", "Transparent");
                    material.SetFloat("_Mode", 3);
                    material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
                    material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    material.SetFloat("_ZWrite", 0);
                    material.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                    material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
                }
                foreach (var binding in color.Textures) BindTexture(material, binding);
            }
            return material;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var obj in IdMap.Values) Release(obj);
            foreach (var avatar in avatars) Release(avatar);
            foreach (var mesh in deformedMeshes) Release(mesh);
            foreach (var mesh in meshes.Values) Release(mesh);
            foreach (var material in materials.Values) Release(material);
            foreach (var image in ownedTextures.Values) Release(image);
        }

        internal static void Release(UnityEngine.Object obj)
        {
            if (!obj) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        internal ExportResult(List<GameObject> roots, Dictionary<string, GameObject> map,
            IReadOnlyList<SceneAnimation> animations)
        {
            Roots = roots.AsReadOnly();
            IdMap = map;
            Animations = animations;
        }
    }

    public sealed class ImportResult
    {
        public SceneDocument Document { get; }
        public IReadOnlyList<string> Diagnostics { get; }

        internal ImportResult(SceneDocument scene, List<string> diagnostics)
        {
            Document = scene;
            Diagnostics = diagnostics.AsReadOnly();
        }
    }

    // Call from the Unity main thread during play. Dispose the result when removing the scene.
    public static partial class UnityScene
    {
        /// <summary>Creates event data without dispatching messages.</summary>
        public static AnimationEvent[] CreateAnimationEvents(SceneAnimation clip,
            Func<ResourceReference, UnityEngine.Object> resolveResource = null)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));
            return clip.Events.Select(e =>
            {
                UnityEngine.Object value = null;
                if (e.ObjectParameter is { } reference)
                {
                    value = resolveResource?.Invoke(reference);
                    if (!value) throw new InvalidOperationException("Unresolved animation event object.");
                }
                return new AnimationEvent
                {
                    time = (float)e.Time, functionName = e.FunctionName, stringParameter = e.StringParameter,
                    floatParameter = e.FloatParameter, intParameter = e.IntParameter, objectReferenceParameter = value,
                    messageOptions = e.DontRequireReceiver ? SendMessageOptions.DontRequireReceiver : SendMessageOptions.RequireReceiver
                };
            }).ToArray();
        }

        private static Component AttachConstraint(GameObject obj, SceneConstraint data,
            IReadOnlyDictionary<string, GameObject> map)
        {
            static Vector3 V(N.Vector3 v) => new Vector3(v.X, v.Y, v.Z);
            var rest = V(data.AtRest);
            var offset = V(data.Offset);
            var axes = (Anim.Axis)data.Axes;
            Anim.IConstraint constraint;
            switch (data.Kind)
            {
                case ConstraintKind.Position:
                    var position = obj.AddComponent<Anim.PositionConstraint>();
                    position.translationAxis = axes;
                    position.translationAtRest = rest;
                    position.translationOffset = offset;
                    constraint = position;
                    break;
                case ConstraintKind.Rotation:
                    var rotation = obj.AddComponent<Anim.RotationConstraint>();
                    rotation.rotationAxis = axes;
                    rotation.rotationAtRest = rest;
                    rotation.rotationOffset = offset;
                    constraint = rotation;
                    break;
                case ConstraintKind.Scale:
                    var scale = obj.AddComponent<Anim.ScaleConstraint>();
                    scale.scalingAxis = axes;
                    scale.scaleAtRest = rest;
                    scale.scaleOffset = offset;
                    constraint = scale;
                    break;
                case ConstraintKind.Parent:
                    var parent = obj.AddComponent<Anim.ParentConstraint>();
                    parent.translationAxis = axes;
                    parent.translationAtRest = rest;
                    parent.rotationAxis = (Anim.Axis)data.Parent.RotationAxes;
                    parent.rotationAtRest = V(data.Parent.RotationAtRest);
                    constraint = parent;
                    break;
                case ConstraintKind.Aim:
                    var aim = obj.AddComponent<Anim.AimConstraint>();
                    aim.rotationAxis = axes;
                    aim.rotationAtRest = rest;
                    aim.rotationOffset = offset;
                    aim.aimVector = V(data.Aim.Direction);
                    aim.upVector = V(data.Aim.Up);
                    aim.worldUpVector = V(data.Aim.WorldUp);
                    aim.worldUpType = (Anim.AimConstraint.WorldUpType)data.Aim.WorldUpType;
                    if (data.Aim.WorldUpId.Length != 0) aim.worldUpObject = map[data.Aim.WorldUpId].transform;
                    constraint = aim;
                    break;
                default: throw new InvalidOperationException("Unknown transform constraint.");
            }
            foreach (var source in data.Sources)
                constraint.AddSource(new Anim.ConstraintSource
                    { sourceTransform = map[source.NodeId].transform, weight = source.Weight });
            if (constraint is Anim.ParentConstraint parents)
            {
                for (int i = 0; i < data.Parent.Offsets.Count; i++)
                {
                    var (translation, rotation) = data.Parent.Offsets[i];
                    parents.SetTranslationOffset(i, V(translation));
                    parents.SetRotationOffset(i, V(rotation));
                }
            }
            constraint.weight = data.Weight;
            constraint.locked = true;
            constraint.constraintActive = data.Active;
            return (Component)constraint;
        }

        /// <summary>Attach caller-owned Legacy clips in importer order to a restored model.</summary>
        public static Animation AttachLegacyAnimation(GameObject root, IReadOnlyList<AnimationClip> clips)
        {
            if (!root) throw new ArgumentNullException(nameof(root));
            if (clips == null || clips.Count == 0 || clips.Any(c => !c || !c.legacy) ||
                clips.Select(c => c.name).Distinct(StringComparer.Ordinal).Count() != clips.Count)
                throw new ArgumentException("Expected uniquely named Legacy clips.", nameof(clips));
            var existing = root.GetComponent<Animation>();
            if (existing && existing.GetClipCount() != 0 || root.GetComponent<Animator>())
                throw new InvalidOperationException("The root already has an animation component.");
            var player = existing ? existing : root.AddComponent<Animation>();
            foreach (var clip in clips) player.AddClip(clip, clip.name);
            player.clip = clips[0];
            player.playAutomatically = true;
            if (existing) return player;
            player.cullingType = root.GetComponentInChildren<SkinnedMeshRenderer>(true)
                ? AnimationCullingType.BasedOnRenderers : AnimationCullingType.AlwaysAnimate;
            return player;
        }

        public static AnimationCurve CreateAnimatorCurve(AnimatorCurve curve)
        {
            if (curve == null) throw new ArgumentNullException(nameof(curve));
            WrapMode Wrap(CurveWrap mode) => mode == CurveWrap.Loop ? WrapMode.Loop :
                mode == CurveWrap.PingPong ? WrapMode.PingPong :
                mode == CurveWrap.Default ? WrapMode.Default :
                mode == CurveWrap.Once ? WrapMode.Once : WrapMode.ClampForever;
            return new AnimationCurve(curve.Keys.Select(k =>
                new Keyframe((float)k.Time, k.Value, k.InSlope, k.OutSlope, k.InWeight, k.OutWeight)
                {
                    weightedMode = (WeightedMode)k.Weights
                }).ToArray())
            {
                preWrapMode = Wrap(curve.PreWrap), postWrapMode = Wrap(curve.PostWrap)
            };
        }

        /// <summary>Creates a caller-owned mask from the imported clip settings.</summary>
        public static AvatarMask CreateAvatarMask(SceneAnimationMask mask)
        {
            if (mask == null) throw new ArgumentNullException(nameof(mask));
            var result = new AvatarMask();
            try
            {
                for (int i = 0; i < mask.Body.Count; i++)
                    result.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, mask.Body[i]);
                result.transformCount = mask.Transforms.Count;
                for (int i = 0; i < result.transformCount; i++)
                {
                    result.SetTransformPath(i, mask.Transforms[i].Path);
                    result.SetTransformActive(i, mask.Transforms[i].Weight > 0);
                }
                return result;
            }
            catch
            {
                ExportResult.Release(result);
                throw;
            }
        }

        private static void OptimizeHierarchy(GameObject owner, IReadOnlyList<string> paths)
        {
            // Runtime-built meshes need explicit bone references even after the Animator is optimized.
            // ModelImporter also accepts leaf names and paths with an outdated parent.
            var names = new HashSet<string>(owner.GetComponentsInChildren<Transform>(true).Select(t => t.name), StringComparer.Ordinal);
            var keep = new HashSet<string>(paths.Select(p => p.Substring(p.LastIndexOf('/') + 1))
                .Where(p => p.Length != 0 && names.Contains(p)), StringComparer.Ordinal);
            var skins = owner.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Select(r => (Renderer: r, Bones: r.bones, Root: r.rootBone))
                .Where(s => s.Bones.Length > 0).ToArray();
            var hidden = skins.Where(s => s.Root && s.Root != owner.transform && !keep.Contains(s.Root.name)).ToArray();
            foreach (var skin in skins)
                foreach (var bone in skin.Bones.Append(skin.Root))
                    if (bone && bone != owner.transform) keep.Add(bone.name);
            AnimatorUtility.OptimizeTransformHierarchy(owner, keep.ToArray());
            foreach (var skin in skins)
            {
                skin.Renderer.bones = skin.Bones;
                skin.Renderer.rootBone = skin.Root;
            }
            // The model importer places a renderer at its root bone if the latter was not exposed.
            foreach (var skin in hidden)
            {
                var t = skin.Renderer.transform;
                if (t == owner.transform || t == skin.Root) continue;
                t.SetPositionAndRotation(skin.Root.position, skin.Root.rotation);
                if (t.parent == skin.Root.parent) t.localScale = skin.Root.localScale;
            }
        }

        public static ExportResult Export(SceneDocument scene, Transform parent = null, Shader shader = null) =>
            Export(scene, parent, shader, null);

        // The host can supply GameObjectUtility in an Editor-only assembly.
        public static ExportResult Export(SceneDocument scene, Transform parent, Shader shader,
            Action<GameObject, uint> writeStaticFlags) =>
            Export(scene, parent, shader, writeStaticFlags, null);

        // Borrow linked resources from the host. Only generated resources belong to ExportResult.
        public static ExportResult Export(SceneDocument scene, Transform parent, Shader shader,
            Action<GameObject, uint> writeStaticFlags, Func<ResourceReference, UnityEngine.Object> resolve) =>
            Export(scene, parent, shader, writeStaticFlags, resolve, null);

        public static ExportResult Export(SceneDocument scene, Transform parent, Shader shader,
            Action<GameObject, uint> writeStaticFlags, Func<ResourceReference, UnityEngine.Object> resolve,
            Action<Material, SceneTextureBinding> bindTexture) =>
            ExportCore(scene, parent, shader, writeStaticFlags, resolve, bindTexture, true);

        /// <summary>Keep every transform for direct track sampling and bone editing.</summary>
        public static ExportResult ExportExpanded(SceneDocument scene, Transform parent = null, Shader shader = null,
            Action<GameObject, uint> writeStaticFlags = null, Func<ResourceReference, UnityEngine.Object> resolve = null,
            Action<Material, SceneTextureBinding> bindTexture = null) =>
            ExportCore(scene, parent, shader, writeStaticFlags, resolve, bindTexture, false);

        private static ExportResult ExportCore(SceneDocument scene, Transform parent, Shader shader,
            Action<GameObject, uint> writeStaticFlags, Func<ResourceReference, UnityEngine.Object> resolve,
            Action<Material, SceneTextureBinding> bindTexture, bool optimize)
        {
            var ordered = scene.Validate();
            var images = scene.Textures;
            bool textured = scene.Materials.Values.Any(m => m.Textures.Count != 0);
            if (textured && (!shader || (bindTexture == null && scene.Materials.Values.Any(m =>
                m.Textures.Count(t => t.IsNormalMap) > 1 || m.Textures.Select(t => t.Property).Distinct().Count() != m.Textures.Count || m.Textures.Any(t => !images.ContainsKey(t.Id))))))
                throw new NotSupportedException("Provide a shader and embedded diffuse, normal or emission images or a texture binding callback.");
            if (scene.Settings.Count != 0)
                throw new NotSupportedException("Use SceneYaml.Export with a .unity file to preserve scene settings.");
            if (scene.PrefabInstances.Count != 0)
                throw new NotSupportedException("Use SceneYaml.Export to preserve prefab links and overrides.");
            foreach (var node in ordered)
            {
                foreach (var component in node.Components)
                    if (resolve == null || component.ClassId is not (23 or 33))
                        throw new NotSupportedException("Use SceneYaml.Export to preserve serialized components.");
                if (node.StaticFlags != 0 && writeStaticFlags == null)
                    throw new NotSupportedException("Provide writeStaticFlags or use SceneYaml.Export to preserve static flags.");
            }
            var map = new Dictionary<string, GameObject>();
            var roots = new List<GameObject>();
            var result = new ExportResult(roots, map, scene.Animations) { ResolveResource = resolve, BindTexture = bindTexture };
            if (textured && bindTexture == null)
                result.BindTexture = (material, binding) => result.BindImage(material, binding, images[binding.Id]);
            var meshes = scene.Meshes;
            var materials = scene.Materials;
            if (!shader && meshes.Count != 0 && UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline)
                shader = Shader.Find("Universal Render Pipeline/Unlit");
            try
            {
                foreach (var node in ordered)
                {
                    var target = node.ParentId == null ? parent : map[node.ParentId].transform;
                    var obj = new GameObject(node.Name);
                    map.Add(node.Id, obj);
                    if (node.ParentId == null) roots.Add(obj);
                    obj.SetActive(node.Active);
                    obj.layer = node.Layer;
                    obj.tag = node.Tag;
                    writeStaticFlags?.Invoke(obj, node.StaticFlags);
                    var t = obj.transform;
                    t.SetParent(target, false);
                    var p = node.LocalPosition;
                    var q = node.LocalRotation;
                    var s = node.LocalScale;
                    t.localPosition = new Vector3(p.X, p.Y, p.Z);
                    t.localRotation = new Quaternion(q.X, q.Y, q.Z, q.W);
                    t.localScale = new Vector3(s.X, s.Y, s.Z);
                    if (node.Camera is { } lens)
                    {
                        var camera = obj.AddComponent<Camera>();
                        camera.orthographic = lens.Orthographic;
                        camera.orthographicSize = lens.OrthographicSize;
                        camera.nearClipPlane = lens.NearClip;
                        camera.farClipPlane = lens.FarClip;
                        camera.sensorSize = new Vector2(lens.SensorSize.X, lens.SensorSize.Y);
                        camera.lensShift = new Vector2(lens.LensShift.X, lens.LensShift.Y);
                        camera.gateFit = (Camera.GateFitMode)lens.GateFit;
                        camera.focusDistance = lens.FocusDistance;
                        camera.focalLength = lens.FocalLength;
                        camera.usePhysicalProperties = lens.Physical;
                        if (!lens.Physical) camera.fieldOfView = lens.FieldOfView;
                    }
                    if (node.Light is { } sourceLight)
                    {
                        var light = obj.AddComponent<Light>();
                        light.type = sourceLight.Kind switch
                        {
                            SceneLightKind.Point => LightType.Point,
                            SceneLightKind.Directional => LightType.Directional,
                            SceneLightKind.Spot => LightType.Spot,
                            SceneLightKind.Rectangle => LightType.Rectangle,
                            _ => throw new InvalidOperationException("Unknown light type.")
                        };
                        var rgb = sourceLight.Color;
                        light.color = new Color(rgb.X, rgb.Y, rgb.Z);
                        light.intensity = sourceLight.Intensity;
                        light.range = sourceLight.Range;
                        light.spotAngle = sourceLight.SpotAngle;
                        light.innerSpotAngle = sourceLight.InnerSpotAngle;
                        light.shadows = sourceLight.HardShadows ? LightShadows.Hard : LightShadows.None;
                    }
                    if (node.MeshId.Length != 0)
                    {
                        if (node.RetainedMeshFilterId.Length != 0)
                            obj.AddComponent<MeshFilter>().sharedMesh = result.GetMesh(meshes[node.RetainedMeshFilterId]);
                        if (node.Deformation == null)
                            result.Attach(obj, meshes[node.MeshId], node.MaterialIds.Select(id => materials[id]), shader, node.RendererEnabled);
                        if (node.MeshCollider && (node.Deformation == null || node.RetainedMeshFilterId.Length != 0))
                            obj.AddComponent<MeshCollider>().sharedMesh = obj.GetComponent<MeshFilter>().sharedMesh;
                    }
                    else if (node.LinkedRendering is { } link)
                        AttachLinks(obj, link, resolve);
                }
                foreach (var node in ordered)
                    if (node.Deformation is { } deformation)
                        result.AttachSkinned(map[node.Id], meshes[node.MeshId], node.MaterialIds.Select(id => materials[id]),
                            shader, deformation, node.RendererEnabled, node.MeshCollider && node.RetainedMeshFilterId.Length == 0);
                foreach (var node in ordered)
                {
                    for (int i = 0; i < node.Constraints.Count; i++)
                        result.ConstraintTargets.Add((node.Id, i), AttachConstraint(map[node.Id], node.Constraints[i], map));
                    if (node.LookAt is { } aim)
                    {
                        var constraint = map[node.Id].AddComponent<Anim.LookAtConstraint>();
                        constraint.AddSource(new Anim.ConstraintSource
                            { sourceTransform = map[aim.TargetId].transform, weight = 1 });
                        constraint.weight = 1;
                        constraint.roll = aim.Roll;
                        if (aim.UpId.Length != 0)
                        {
                            constraint.worldUpObject = map[aim.UpId].transform;
                            constraint.useUpObject = true;
                        }
                        constraint.locked = true;
                        constraint.constraintActive = true;
                    }
                    if (node.Lods.Count != 0)
                    {
                        var group = map[node.Id].AddComponent<LODGroup>();
                        var levels = new LOD[node.Lods.Count];
                        for (int i = 0; i < levels.Length; i++)
                        {
                            var level = node.Lods[i];
                            float height = Mathf.Clamp01(level.ScreenRelativeTransitionHeight);
                            // The FBX importer can append 0.01 after a smaller threshold.
                            // SetLODs requires strict descent. Keep the source value in the package.
                            if (i > 0 && height >= levels[i - 1].screenRelativeTransitionHeight)
                            {
                                float previous = levels[i - 1].screenRelativeTransitionHeight;
                                if (previous <= 0) throw new System.IO.InvalidDataException("Cannot add a level below zero.");
                                height = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(previous) - 1);
                            }
                            levels[i] = new LOD(height, level.RendererIds.Select(id => map[id].GetComponent<Renderer>()).ToArray());
                        }
                        group.SetLODs(levels);
                        group.RecalculateBounds();
                    }
                    if (node.LegacyPlayer is { } player) result.AddLegacyPlayer(map[node.Id], player);
                    if (node.GenericAvatar is { } rig) result.AttachAvatar(map[node.Id], rig);
                    if (node.HumanoidAvatar is { } human) result.AttachHumanoid(map[node.Id], human);
                }
                result.FinishMeshes();
                result.CaptureMotionOrigins();
                if (optimize)
                {
                    foreach (var node in ordered)
                    {
                        if (node.OptimizedHierarchyPaths is not { } paths) continue;
                        OptimizeHierarchy(map[node.Id], paths);
                    }
                    foreach (var node in ordered)
                        if (!map[node.Id]) map.Remove(node.Id);
                }
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        private static void AttachLinks(GameObject obj, LinkedRendering link,
            Func<ResourceReference, UnityEngine.Object> resolve)
        {
            T Borrow<T>(ResourceReference reference) where T : UnityEngine.Object
            {
                if (reference.IsNull) return null;
                if (resolve(reference) is T resource && resource) return resource;
                throw new InvalidOperationException($"Expected a resolved {typeof(T).Name}.");
            }

            if (link.Mesh is { } mesh)
                obj.AddComponent<MeshFilter>().sharedMesh = Borrow<Mesh>(mesh);
            if (link.Renderer == null) return;
            var materials = new List<Material>();
            foreach (var slot in link.Materials) materials.Add(Borrow<Material>(slot));
            var renderer = obj.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials.ToArray();
            renderer.enabled = link.Enabled;
        }

        public static ImportResult Import(IEnumerable<GameObject> roots,
            LossPolicy policy = LossPolicy.Strict, IReadOnlyDictionary<string, GameObject> idMap = null) =>
            Import(roots, policy, idMap, null);

        public static ImportResult Import(IEnumerable<GameObject> roots, LossPolicy policy,
            IReadOnlyDictionary<string, GameObject> idMap, Func<GameObject, uint> readStaticFlags)
        {
            var scene = new SceneDocument { SourceUnityVersion = Application.unityVersion };
            var diagnostics = new List<string>();
            var ids = new Dictionary<GameObject, string>();
            if (idMap != null)
                foreach (var pair in idMap)
                    if (pair.Value) ids.Add(pair.Value, pair.Key);

            var visited = new HashSet<GameObject>();
            var queue = new Queue<(GameObject obj, string parent)>();
            foreach (var root in roots) queue.Enqueue((root, null));
            while (queue.Count > 0)
            {
                var (obj, parent) = queue.Dequeue();
                if (!obj || !visited.Add(obj))
                    throw new ArgumentException("Missing or overlapping roots.", nameof(roots));
                if (!ids.TryGetValue(obj, out string id)) id = Guid.NewGuid().ToString("N");
                foreach (var component in obj.GetComponents<Component>())
                {
                    if (component && component.GetType() == typeof(Transform)) continue;
                    string type = component ? component.GetType().FullName : "missing script";
                    diagnostics.Add($"{id}: unsupported component {type}");
                }
                if (readStaticFlags == null && obj.isStatic)
                    diagnostics.Add($"{id}: static flags omitted, provide readStaticFlags for the exact mask");
                if (policy != LossPolicy.AllowLoss && diagnostics.Count > 0)
                    throw new NotSupportedException(diagnostics[0]);

                var node = scene.AddNode(id, obj.name, parent);
                node.Active = obj.activeSelf;
                node.Layer = obj.layer;
                node.Tag = obj.tag;
                node.StaticFlags = readStaticFlags?.Invoke(obj) ?? 0;
                var t = obj.transform;
                var p = t.localPosition;
                var q = t.localRotation;
                var s = t.localScale;
                node.LocalPosition = new N.Vector3(p.x, p.y, p.z);
                node.LocalRotation = new N.Quaternion(q.x, q.y, q.z, q.w);
                node.LocalScale = new N.Vector3(s.x, s.y, s.z);
                for (int i = 0; i < t.childCount; i++)
                    queue.Enqueue((t.GetChild(i).gameObject, id));
            }
            scene.Validate();
            return new ImportResult(scene, diagnostics);
        }
    }
}
