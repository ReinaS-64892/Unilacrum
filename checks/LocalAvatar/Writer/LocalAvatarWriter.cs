// SPDX-License-Identifier: AGPL-3.0-or-later
#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Security.Cryptography;
using Unilacrum.Prefabs;

namespace Unilacrum.AssetBundle;

// Both the standalone Writer and in-process NDMF hosts use this profile.
// The caller owns the scene, output stream and publication of license notices.
internal static class LocalAvatarWriter
{
    // Cache only the derived block stream. Sampler, names and other metadata
    // can change without regenerating it. Never store the source pixels here.
    internal static byte[] CachedTexture(SceneTexture image, TextureBlockFormat format, bool dxt5nm)
    {
        if (ImportCacheEntry.UserCache is not { } root || image.Rgba32.Length < 65536)
            return PrefabBundleWriter.EncodeTexture(image, format, dxt5nm);
        string key = FormattableString.Invariant(
            $"blocks:v1:{TextureBlockEncoder.NativeAvailable}:{format}:{image.Width}:{image.Height}:{image.MipCount}:{image.Linear}:{dxt5nm}");
        var cache = new ImportCacheEntry(Path.Combine(root, "Unilacrum", "texture-blocks"),
            key, SHA256.HashData(image.Rgba32));
        int bytes = TextureBlockEncoder.ByteCount(image.Width, image.Height, image.MipCount, format);
        if (cache.Read(bytes) is { } hit) return hit;
        var data = PrefabBundleWriter.EncodeTexture(image, format, dxt5nm);
        cache.Write(data);
        return data;
    }

    static ReadOnlyMemory<byte> CachedShader(byte[] source)
    {
        if (ImportCacheEntry.UserCache is not { } root)
            return PrefabBundleWriter.CompressShader(source);
        var cache = new ImportCacheEntry(Path.Combine(root, "Unilacrum", "shader-lz4"),
            "shader:L09_HC:v1", SHA256.HashData(source));
        if (cache.Read() is { } hit) return hit;
        var block = PrefabBundleWriter.CompressShader(source);
        cache.Write(block.Span);
        return block;
    }

    internal static void WriteCompiled(Stream output, SceneDocument scene, string metadata,
        BundleTarget target = BundleTarget.StandaloneWindows64,
        Func<SceneTexture, TextureBlockFormat, bool, byte[]>? encodeTexture = null)
    {
        var root = scene.Roots.Single();
        bool compiled = root.Snapshots.Keys.Any(k => k.StartsWith("AvatarMaterial.", StringComparison.Ordinal));
        if (!compiled || root.HumanoidAvatar == null || !root.Snapshots.ContainsKey("Animator.avatar") ||
            !root.Snapshots.ContainsKey("AvatarDescriptor") || root.Snapshots.ContainsKey("PipelineManager"))
            throw new InvalidDataException("Expected standalone Humanoid output with compiled shaders.");
        if (target != BundleTarget.StandaloneWindows64 && target != BundleTarget.Android)
            throw new NotSupportedException($"Unsupported Local Test target {target}.");
        Write(output, scene, metadata, useDescriptor: true, captured: false, target, encodeTexture);
    }

    internal static void Write(Stream output, SceneDocument scene, string metadata, bool useDescriptor, bool captured,
        BundleTarget target = BundleTarget.StandaloneWindows64,
        Func<SceneTexture, TextureBlockFormat, bool, byte[]>? encodeTexture = null)
    {
        var root = scene.Roots.Single();
        if (!scene.Nodes.Any(n => n.MeshId.Length > 0)) throw new InvalidDataException("No meshes.");

        using var json = JsonDocument.Parse(File.ReadAllText(metadata));
        var settings = json.RootElement;
        AvatarProfile.Script Script(string name) =>
            settings.GetProperty(name).GetString()?.Split('|') is [var assembly, var ns, var type]
                ? new(assembly, ns, type) : throw new InvalidDataException(name);
        Vector3 ViewPosition()
        {
            if (useDescriptor)
            {
                var view = root.Snapshots["AvatarDescriptor"]["ViewPosition"];
                if (captured)
                {
                    var pipeline = root.Snapshots["PipelineManager"];
                    var expected = Script("pipeline");
                    if (pipeline.TypeName != expected.Name || pipeline.TypeNamespace != expected.Namespace ||
                        pipeline.AssemblyName != expected.Assembly)
                        throw new InvalidDataException("The captured pipeline does not match this Local Test profile.");
                }
                return new Vector3(view["x"].GetValue<float>(), view["y"].GetValue<float>(), view["z"].GetValue<float>());
            }
            var point = settings.GetProperty("view");
            return new Vector3(point.GetProperty("x").GetSingle(), point.GetProperty("y").GetSingle(), point.GetProperty("z").GetSingle());
        }
        var profile = new AvatarProfile(Script("descriptor"), Script("pipeline"), ViewPosition(), Script("testMarker"));
        if (target == BundleTarget.Android)
        {
            profile.LocalTestId = $"avtr_{Guid.NewGuid():D}";
            profile.CompressTextures = true;
            profile.EncodeTexture = encodeTexture;
        }
        else
        {
            profile.CompressTextures = Environment.GetEnvironmentVariable("ULAC_LOCAL_TEXTURES") switch
            {
                null or "" or "rgba" => false,
                "bc" => true,
                _ => throw new ArgumentException("ULAC_LOCAL_TEXTURES must be rgba or bc.")
            };
            if (profile.CompressTextures && Environment.GetEnvironmentVariable("ULAC_TEXTURE_CACHE") != "0")
                profile.EncodeTexture = CachedTexture;

            profile.EncodeLocalShader = Environment.GetEnvironmentVariable("ULAC_LOCAL_SHADER") switch
            {
                null or "" or "literal" => PrefabBundleWriter.LiteralShader,
                "cache" => Environment.GetEnvironmentVariable("ULAC_SHADER_CACHE") == "0"
                    ? PrefabBundleWriter.CompressShader : CachedShader,
                "classic" => PrefabBundleWriter.CompressShader,
                _ => throw new ArgumentException("ULAC_LOCAL_SHADER must be cache, literal or classic.")
            };
        }

        // The SDK names the prefab after the captured pipeline. Beacon and
        // older captures without an ID still need a unique local container.
        string? id = root.Snapshots.TryGetValue("PipelineManager", out var manager)
            ? manager.Fields.SingleOrDefault(f => f.Name == "blueprintId")?.GetValue<string>() : null;
        if (string.IsNullOrEmpty(id)) id = profile.LocalTestId ?? $"avtr_{Guid.NewGuid():D}";
        string bundleRoot = $"prefab-id-v1_{id}_{Random.Shared.NextInt64(10_000_000_000L):D10}";
        var compression = target == BundleTarget.Android ? BundleCompression.LzmaAuto : Environment.GetEnvironmentVariable("ULAC_LOCAL_LZMA") switch
        {
            "fast" => BundleCompression.LzmaFast,
            null or "" or "none" => BundleCompression.None,
            "compact" => BundleCompression.LzmaParallel,
            "classic" => BundleCompression.LzmaAuto,
            _ => throw new ArgumentException("ULAC_LOCAL_LZMA must be none, fast, compact or classic.")
        };
        string originalName = root.Name;
        try
        {
            root.Name = bundleRoot;
            PrefabBundleWriter.Write(output, scene, bundleRoot + ".prefab.unity3d",
                target, compression, profile);
        }
        finally { root.Name = originalName; }
    }
}
