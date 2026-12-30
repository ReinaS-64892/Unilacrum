// SPDX-License-Identifier: AGPL-3.0-or-later
using Google.Protobuf;
using V = Unilacrum.ComponentValue;
using Document = Unilacrum.Yaml.Wire.Document;
using YamlFile = Unilacrum.Yaml.Wire.YamlFile;

namespace Unilacrum.Prefabs;

internal sealed partial class AvatarPlayback
{
    internal YamlAssetCache YamlCache { get; init; } = new();
    internal int Workers { get; init; } = Math.Min(Environment.ProcessorCount, 4);
    internal Func<string, long, Type?>? ResolveScript { get; init; }
    sealed record ClipProjection(ImportCacheEntry Cache)
    {
        internal List<int> MaterialRanks { get; } = new();
    }
    sealed record Source(YamlFile? File, ImportCacheEntry? Projection, Wire.ObjectSnapshot? Clip);
    readonly Dictionary<Id, Source> prepared = new();

    Source LoadSource(Id id, string path)
    {
        using var stream = File.OpenRead(path);
        var digest = YamlCache.Digest(stream);
        var cache = path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)
            ? YamlCache.Entry("clips", digest, id.Local.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null;
        if (cache?.Read() is { } bytes)
        {
            try
            {
                var clip = Wire.ObjectSnapshot.Parser.ParseFrom(bytes);
                if (clip.TypeName == "AnimationClip") return new(null, cache, clip);
            }
            catch (InvalidProtocolBufferException) { }
        }
        return new(YamlCache.ReadDocuments(stream, digest), cache, null);
    }

    // Work only on reachable sibling inputs. Do not allocate keys, mutate
    // controller fields, resolve dependencies or change traversal order here.
    IEnumerable<T> Prefetch<T>(IEnumerable<T> items, Func<T, Id> target)
    {
        if (Workers <= 1) return items;
        return Batches();

        IEnumerable<T> Batches()
        {
            foreach (var batch in items.Chunk(Math.Min(Workers, 8)))
            {
                // Local motions in a large controller share one parsed file.
                // Never reopen it per state or prefetch two subassets separately.
                var jobs = batch.Select(target).Where(id => id.Local != 0 && !keys.ContainsKey(id) &&
                    !documents.ContainsKey(id.Guid) && !prepared.ContainsKey(id) &&
                    files.TryGetValue(id.Guid, out var path) &&
                    Path.GetExtension(path).ToLowerInvariant() is ".anim" or ".controller" or ".overridecontroller" or ".mask")
                    .DistinctBy(id => id.Guid).ToArray();
                if (jobs.Length < 2)
                {
                    foreach (var item in batch) yield return item;
                    continue;
                }
                var paths = jobs.Select(id => resolve(id.Guid)).ToArray();
                var sources = new Source?[jobs.Length];
                Parallel.For(0, jobs.Length, i =>
                {
                    // Retry failures in the ordinary reader to report the
                    // first error with its original asset and owner context.
                    try { sources[i] = LoadSource(jobs[i], paths[i]); }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
                        or NotSupportedException or FormatException or ArgumentException) { }
                });
                for (int i = 0; i < jobs.Length; i++)
                    if (sources[i] is { } source) prepared.Add(jobs[i], source);
                try { foreach (var item in batch) yield return item; }
                finally { foreach (var id in jobs) prepared.Remove(id); }
            }
        }
    }

    YamlFile ReadDocuments(Id id, string path)
    {
        if (prepared.Remove(id, out var source) && source.File != null) return source.File;
        using var stream = File.OpenRead(path);
        return YamlCache.ReadDocuments(stream);
    }

    // A hit takes the same place in the ordered key table as a new projection.
    // The logical path can change even when the source bytes stay identical.
    Entry? ReadMotion(Id id, int level = 0)
    {
        if (!files.TryGetValue(id.Guid, out var path) || !path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            return Read(id);
        if (!prepared.Remove(id, out var source)) source = LoadSource(id, resolve(id.Guid));
        if (source.Clip is not { } clip || !RebindClip(clip, id, out var pose))
            return Read(id, input: source.File) with
            {
                Projection = source.Projection == null ? null : new ClipProjection(source.Projection)
            };
        string key = "AvatarClip." + keys.Count;
        clip.Key = key;
        clip.Fields.Single(f => f.Name == "assetPath").Text = AssetPath(resolve(id.Guid));
        keys.Add(id, (key, "AnimationClip"));
        if (pose.Local != 0) RestoreEditorPose(clip, pose, level);
        var snapshot = new ObjectSnapshot(clip);
        looping[id] = snapshot["loop"].GetValue<bool>();
        root.AddSnapshot(snapshot);
        return null;
    }

    string EditorScript(V pointer)
    {
        var id = Pointer(pointer);
        return ResolveScript?.Invoke(id.Guid, id.Local)?.FullName ?? "";
    }

    partial void RestoreEditorPose(Wire.ObjectSnapshot clip, Id pose, int level);

    // The sampled values depend on the referenced clip's authored curves.
    // Fingerprint the actual document used by this import once per pose.
    readonly Dictionary<Id, string> poseDigests = new();
    string PoseDigest(Id pose)
    {
        if (poseDigests.TryGetValue(pose, out var digest)) return digest;
        var document = new Document();
        Read(pose, "AnimationClip").Fields.CopyTo(document);
        digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(document.ToByteArray()));
        poseDigests.Add(pose, digest);
        return digest;
    }

    // Cache only the projection. Validate script bindings in the current
    // project and replay material resolution in source order on the main
    // thread, even when the serialized tracks have a different order.
    bool RebindClip(Wire.ObjectSnapshot clip, Id owner, out Id pose)
    {
        pose = default;
        var metadata = clip.Fields[^1];
        if (metadata.Name != "cacheBindings") return true;
        clip.Fields.RemoveAt(clip.Fields.Count - 1);
        var bindings = V.FromDocument(Document.Parser.ParseFrom(metadata.BinaryValue));
        foreach (var binding in bindings["scripts"].Items)
        {
            var pointer = binding["pointer"];
            if ((Script(pointer) ?? "") != Str(binding, "player") ||
                EditorScript(pointer) != Str(binding, "editor")) return false;
        }
        if (Field(bindings, "pose") is { } reference)
        {
            pose = Pointer(reference, owner.Guid);
            // Reimport from source if a previously sampled pose disappeared.
            if (!files.ContainsKey(pose.Guid)) return false;
            if (PoseDigest(pose) != Str(bindings, "digest")) return false;
        }
        var tracks = clip.Fields.Single(f => f.Name == "materialCurves").Children;
        foreach (var binding in bindings["materials"].Items)
        {
            var frames = tracks[Int(binding, "track")].Children.Single(f => f.Name == "frames").Children;
            int i = 0;
            foreach (var pointer in binding["pointers"].Items)
                frames[i++].Children.Single(f => f.Name == "material").Reference =
                    Pointer(pointer).Local == 0 ? "" : material(pointer);
        }
        return true;
    }

    void SaveClip(Entry entry, ObjectSnapshot snapshot)
    {
        // Do not cache a repaired curve or a clip sampled from a repaired pose.
        if (repairedTangents != 0 || entry.Projection is not { } projection) return;
        var fields = entry.Fields;
        var settings = fields["m_AnimationClipSettings"];
        var reference = Field(settings, "m_AdditiveReferencePoseClip");
        var pose = Pointer(reference, entry.Id.Guid);
        bool additive = Bool(settings, "m_HasAdditiveReferencePose");
        // Editor-only links without sampled curves can refer to proxy motions.
        if (pose.Local != 0 && !additive) return;
        var scripts = new List<V>();
        var curves = List(fields, "m_FloatCurves");
        if (additive) curves = curves.Concat(List(Read(pose, "AnimationClip").Fields, "m_FloatCurves"));
        foreach (var curve in curves)
        {
            if (Int(curve, "classID") != 114) continue;
            if (Field(curve, "script") is not { } pointer) return;
            scripts.Add(V.Mapping(("pointer", pointer), ("player", V.Text(Script(pointer) ?? "")),
                ("editor", V.Text(EditorScript(pointer)))));
        }
        var ranks = projection.MaterialRanks;
        var tracks = new int[ranks.Count];
        int index = 0;
        foreach (int i in Enumerable.Range(0, ranks.Count).OrderBy(i => ranks[i])) tracks[i] = index++;
        var materials = List(fields, "m_PPtrCurves").Select((curve, i) =>
            V.Mapping(("track", V.Text(tracks[i].ToString(System.Globalization.CultureInfo.InvariantCulture))),
                ("pointers", V.Sequence(curve["curve"].Items.Select(frame => frame["value"]).ToArray())))).ToArray();
        if (!additive && scripts.Count == 0 && materials.Length == 0)
        {
            projection.Cache.Write(snapshot.Data.ToByteArray());
            return;
        }
        var dependencies = new Document();
        var bindings = new List<(string, V)> { ("scripts", V.Sequence(scripts.ToArray())), ("materials", V.Sequence(materials)) };
        if (additive)
        {
            bindings.Add(("pose", reference!));
            bindings.Add(("digest", V.Text(PoseDigest(pose))));
        }
        V.Mapping(bindings.ToArray()).CopyTo(dependencies);
        var data = snapshot.Data;
        data.Fields.Add(new Wire.SnapshotField { Name = "cacheBindings", BinaryValue = dependencies.ToByteString() });
        try { projection.Cache.Write(data.ToByteArray()); }
        finally { data.Fields.RemoveAt(data.Fields.Count - 1); }
    }
}
