// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using Google.Protobuf;
using Unilacrum.Yaml;
using YamlFile = Unilacrum.Yaml.Wire.YamlFile;

namespace Unilacrum.Prefabs;

/// <summary>Cache only source-local projections. Every read returns a private,
/// mutable document. No prefab expansion or asset lookup occurs here.</summary>
internal sealed class YamlAssetCache
{
    readonly string? root;
    readonly string version = $"{typeof(YamlAssetCache).Module.ModuleVersionId}:{typeof(SceneYaml).Module.ModuleVersionId}:" +
        $"{typeof(SceneDocument).Module.ModuleVersionId}:{typeof(VYaml.Parser.YamlParser).Module.ModuleVersionId}:{typeof(YamlDotNet.Core.Parser).Module.ModuleVersionId}:{Environment.Version}";

    internal YamlAssetCache(bool enabled = true)
    {
        if (enabled && Environment.GetEnvironmentVariable("ULAC_YAML_CACHE") != "0" &&
            ImportCacheEntry.UserCache is { } dir)
            root = Path.Combine(dir, "Unilacrum", "yaml", "v1");
    }

    internal byte[]? Digest(Stream input)
    {
        if (root == null || !input.CanSeek || input.Position != 0) return null;
        try { return SHA256.HashData(input); }
        finally { input.Position = 0; }
    }

    internal ImportCacheEntry? Entry(string kind, byte[]? digest, string variant = "") =>
        root == null || digest == null ? null :
            new(Path.Combine(root, kind), $"{version}:{kind}:{variant}", digest);

    internal YamlFile ReadDocuments(Stream input, byte[]? digest = null)
    {
        var cache = Entry("documents", digest ?? Digest(input));
        if (cache?.Read() is { } bytes)
        {
            try
            {
                var file = YamlFile.Parser.ParseFrom(bytes);
                if (file.Major == 1) return file;
            }
            catch (InvalidProtocolBufferException) { }
        }
        var result = YamlProtobuf.ToMessage(UnityImportReader.Read(input), includeSource: false);
        cache?.Write(result.ToByteArray());
        return result;
    }

    internal SceneDocument ReadScene(Stream input, Action<string>? warnUnattached = null, bool hierarchyOnly = false)
    {
        var cache = Entry("prefabs", Digest(input));
        if (cache?.Read() is { } bytes)
        {
            using var buffer = new MemoryStream(bytes, writable: false);
            try
            {
                var manifest = Wire.Manifest.Parser.ParseDelimitedFrom(buffer);
                var scene = Wire.Scene.Parser.ParseDelimitedFrom(buffer);
                if (buffer.Position == buffer.Length) return new SceneDocument(manifest, scene);
            }
            catch (InvalidProtocolBufferException) { }
        }
        var imported = SceneYaml.Import(UnityImportReader.Read(input), allowLoss: hierarchyOnly || warnUnattached != null);
        foreach (var omission in imported.Omissions)
        {
            // Discovery needs ownership and parent links, never UI layout.
            if (hierarchyOnly && omission.Kind == OmissionKind.RectTransformLayout) continue;
            if (omission.Kind != OmissionKind.Unattached || warnUnattached == null)
                throw new NotSupportedException(omission.Description);
            warnUnattached(omission.Description);
        }
        var result = imported.Document;
        // Strict readers must never see a lossy cache hit. Repeat diagnostics on every scan.
        if (cache != null && imported.Omissions.Count == 0)
        {
            using var buffer = new MemoryStream();
            result.Manifest.WriteDelimitedTo(buffer);
            result.Data.WriteDelimitedTo(buffer);
            cache.Write(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        }
        return result;
    }
}
