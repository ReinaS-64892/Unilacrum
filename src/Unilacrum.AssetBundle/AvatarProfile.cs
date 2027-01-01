// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Numerics;

namespace Unilacrum.AssetBundle
{
    /// <summary>Component identities and view position for an avatar prefab.</summary>
    public sealed class AvatarProfile
    {
        public sealed class Script
        {
            public string Assembly { get; }
            public string Namespace { get; }
            public string Name { get; }

            public Script(string assembly, string ns, string name)
            {
                if (string.IsNullOrEmpty(assembly) || !assembly.EndsWith(".dll", StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(assembly)) ||
                    assembly.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0 || string.IsNullOrWhiteSpace(name) ||
                    name.Contains('\0') || ns?.Contains('\0') == true)
                    throw new ArgumentException("Expected a script type and assembly filename.");
                Assembly = assembly;
                Namespace = ns ?? throw new ArgumentNullException(nameof(ns));
                Name = name;
            }
        }

        public Script Descriptor { get; }
        public Script Pipeline { get; }
        public Script? TestMarker { get; }
        public Vector3 ViewPosition { get; }
        /// <summary>Explicit upload destination. A Local Test may carry a captured
        /// PipelineManager ID while leaving this property empty.</summary>
        public string BlueprintId { get; } = "";
        // A check without an assigned blueprint still needs a unique filename.
        internal string ContainerId { get; } = "";
        // Android Local Test uses a temporary pipeline ID without an upload destination.
        internal string? LocalTestId { get; set; }
        internal Func<byte[], ReadOnlyMemory<byte>>? EncodeLocalShader { get; set; }
        internal readonly System.Collections.Generic.Dictionary<string, MetalStage[]> MetalPrograms = new();
        /// <summary>Use target-specific block compression for eligible player textures.
        /// Enabled for upload and anonymous verification, opt-in for Local Test.</summary>
        public bool CompressTextures { get; set; }
        internal Func<SceneTexture, TextureBlockFormat, bool, byte[]>? EncodeTexture { get; set; }
        internal Script[] Scripts => TestMarker == null
            ? new[] { Descriptor, Pipeline }
            : new[] { Descriptor, Pipeline, TestMarker };

        public AvatarProfile(Script descriptor, Script pipeline, Vector3 viewPosition, Script? testMarker = null)
        {
            if (!float.IsFinite(viewPosition.X) || !float.IsFinite(viewPosition.Y) || !float.IsFinite(viewPosition.Z))
                throw new InvalidDataException("Expected a finite view position.");
            Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
            Pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
            ViewPosition = viewPosition;
            TestMarker = testMarker;
        }

        AvatarProfile(Script descriptor, Script pipeline, Vector3 viewPosition, string containerId, bool anonymous)
            : this(descriptor, pipeline, viewPosition)
        {
            ContainerId = containerId;
            BlueprintId = anonymous ? "" : containerId;
            CompressTextures = true;
        }

        /// <summary>Bind a captured avatar to a separately supplied upload destination.
        /// The scene itself never supplies a destination or a Local Test marker.</summary>
        public static AvatarProfile ForUpload(SceneNode root, string blueprintId) =>
            Captured(root, blueprintId, anonymous: false);

        /// <summary>Verify an unassigned avatar with a temporary container name and an empty pipeline ID.</summary>
        public static AvatarProfile ForAnonymousCheck(SceneNode root, string temporaryId) =>
            Captured(root, temporaryId, anonymous: true);

        /// <summary>Validate an avatar container identifier without reading or changing a scene.</summary>
        public static bool IsValidContainerId(string? value) =>
            value != null && value.StartsWith("avtr_", StringComparison.Ordinal) &&
            Guid.TryParseExact(value.Substring(5), "D", out var id) && id != Guid.Empty && value == $"avtr_{id:D}";

        static AvatarProfile Captured(SceneNode root, string blueprintId, bool anonymous)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            if (!IsValidContainerId(blueprintId))
                throw new ArgumentException("Expected a canonical avatar blueprint ID.", nameof(blueprintId));
            Script Identity(string key, string assembly, string ns, string type)
            {
                if (!root.Snapshots.TryGetValue(key, out var s) || s.TypeName != type ||
                    s.TypeNamespace != ns || s.AssemblyName != assembly)
                    throw new InvalidDataException($"Unexpected or missing {key} identity.");
                return new Script(assembly, ns, type);
            }
            var descriptor = Identity("AvatarDescriptor", "VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCAvatarDescriptor");
            var pipeline = Identity("PipelineManager", "VRCCore-Editor.dll", "VRC.Core", "PipelineManager");
            var point = root.Snapshots["AvatarDescriptor"]["ViewPosition"];
            return new AvatarProfile(descriptor, pipeline, new Vector3(point["x"].GetValue<float>(),
                point["y"].GetValue<float>(), point["z"].GetValue<float>()), blueprintId, anonymous);
        }
    }
}
