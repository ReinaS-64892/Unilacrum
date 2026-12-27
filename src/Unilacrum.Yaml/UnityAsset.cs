// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Unilacrum.Yaml
{
    public sealed class UnityAsset
    {
        public string Path { get; }
        public string? Guid { get; }
        public UnityYamlFile? Content { get; }
        public UnityYamlFile? Metadata { get; }
        private readonly Dictionary<long, UnityDocument> objects = new();

        public UnityAsset(string path, UnityYamlFile? content, UnityYamlFile? metadata = null)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Missing asset path.", nameof(path));
            Path = path;
            Content = content;
            Metadata = metadata;
            if (metadata != null)
            {
                if (metadata.Documents.Count != 1 || metadata.Documents[0].Root is not YamlMapping root)
                    throw new InvalidDataException($"{path}.meta: expected a single mapping.");
                var values = root.Values("guid").ToList();
                if (values.Count != 1 || values[0] is not YamlScalar value ||
                    !ValidGuid(value.Value) || value.Value == ZeroGuid)
                    throw new InvalidDataException($"{path}.meta: expected one nonzero 32-digit hexadecimal guid.");
                Guid = value.Value.ToLowerInvariant();
            }
            if (content != null)
                foreach (var doc in content.Documents)
                    if (doc.FileId is long id) objects.Add(id, doc);
        }

        internal const string ZeroGuid = "00000000000000000000000000000000";
        internal static bool ValidGuid(string value) => value.Length == 32 && value.All(Uri.IsHexDigit);
        internal bool HasObjectTable => objects.Count > 0;
        public UnityDocument? Find(long fileId) => objects.TryGetValue(fileId, out var doc) ? doc : null;
    }

    public enum ReferenceStatus
    {
        Null, Resolved, BuiltIn, AssetOnly, MissingGuid, MissingFileId, AmbiguousGuid, Invalid
    }

    public sealed class UnityReference
    {
        public UnityAsset Source { get; }
        public bool FromMetadata { get; }
        public long? SourceFileId { get; }
        public int Line { get; }
        public string PropertyPath { get; }
        public long? FileId { get; }
        public string? Guid { get; }
        public int? Type { get; }
        public ReferenceStatus Status { get; }
        public UnityAsset? Target { get; }
        public UnityDocument? TargetDocument { get; }

        internal UnityReference(UnityAsset source, bool metadata, UnityDocument doc, string path,
            YamlMapping mapping, IReadOnlyDictionary<string, List<UnityAsset>> byGuid)
        {
            Source = source;
            FromMetadata = metadata;
            SourceFileId = doc.FileId;
            Line = mapping.Line;
            PropertyPath = path;
            Status = ReferenceStatus.Invalid;
            var fields = new Dictionary<string, string>();
            foreach (var (key, value) in mapping.Entries)
            {
                if (key is not YamlScalar k || value is not YamlScalar v ||
                    !fields.TryAdd(k.Value, v.Value)) return;
            }
            if (!long.TryParse(fields["fileID"], NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out long fileId)) return;
            FileId = fileId;
            if (fields.TryGetValue("type", out var type))
            {
                if (!int.TryParse(type, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number)) return;
                Type = number;
            }
            if (fields.TryGetValue("guid", out string? guid))
            {
                if (!UnityAsset.ValidGuid(guid)) return;
                Guid = guid.ToLowerInvariant();
            }
            (Status, Target, TargetDocument) = Resolve(source, fileId, Guid, byGuid);
        }

        internal static (ReferenceStatus Status, UnityAsset? Asset, UnityDocument? Document) Resolve(
            UnityAsset source, long fileId, string? guid, IReadOnlyDictionary<string, List<UnityAsset>> byGuid)
        {
            if (fileId == 0) return (ReferenceStatus.Null, null, null);
            var target = source;
            if (guid != null && guid != UnityAsset.ZeroGuid)
            {
                if (guid is "0000000000000000e000000000000000" or "0000000000000000f000000000000000")
                    return (ReferenceStatus.BuiltIn, null, null);
                if (!byGuid.TryGetValue(guid, out var matches)) return (ReferenceStatus.MissingGuid, null, null);
                if (matches.Count != 1) return (ReferenceStatus.AmbiguousGuid, null, null);
                target = matches[0];
            }
            var document = target.Find(fileId);
            var status = document != null ? ReferenceStatus.Resolved :
                target.HasObjectTable ? ReferenceStatus.MissingFileId : ReferenceStatus.AssetOnly;
            return (status, target, document);
        }
    }
}
