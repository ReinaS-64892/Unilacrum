// SPDX-License-Identifier: AGPL-3.0-or-later
using Google.Protobuf;
using YamlFile = Unilacrum.Yaml.Wire.YamlFile;

namespace Unilacrum.Prefabs;

internal sealed partial class AvatarPlayback
{
    internal YamlAssetCache YamlCache { get; init; } = new();
    internal int Workers { get; init; } = Math.Min(Environment.ProcessorCount, 4);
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
    Entry? ReadMotion(Id id)
    {
        if (!files.TryGetValue(id.Guid, out var path) || !path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            return Read(id);
        if (!prepared.Remove(id, out var source)) source = LoadSource(id, resolve(id.Guid));
        if (source.Clip is not { } clip)
            return Read(id, input: source.File) with { Projection = source.Projection };
        string key = "AvatarClip." + keys.Count;
        clip.Key = key;
        clip.Fields.Single(f => f.Name == "assetPath").Text = AssetPath(resolve(id.Guid));
        var snapshot = new ObjectSnapshot(clip);
        keys.Add(id, (key, "AnimationClip"));
        looping[id] = snapshot["loop"].GetValue<bool>();
        root.AddSnapshot(snapshot);
        return null;
    }

    static void SaveClip(Entry entry, ObjectSnapshot snapshot)
    {
        if (entry.Projection == null) return;
        // The source alone cannot identify material slots, external additive
        // poses or script bindings. Always resolve these in the current host.
        var fields = entry.Fields;
        var settings = fields["m_AnimationClipSettings"];
        if (List(fields, "m_PPtrCurves").Any() || Bool(settings, "m_HasAdditiveReferencePose") ||
            Field(settings, "m_AdditiveReferencePoseClip") is { } pose && Str(pose, "fileID") != "0" ||
            List(fields, "m_FloatCurves").Any(c => Int(c, "classID") == 114)) return;
        entry.Projection.Write(snapshot.Data.ToByteArray());
    }
}
