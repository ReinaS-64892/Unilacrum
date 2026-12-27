// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Unilacrum.Yaml;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: YamlReport UNITY_PROJECT NEW_REPORT.json");
    return 2;
}

var index = UnityProject.Scan(args[0]);
var report = new
{
    index.Diagnostics,
    Assets = index.Assets.Select(asset => new
    {
        asset.Path, asset.Guid,
        Documents = asset.Content?.Documents.Select(d => new
        {
            d.ClassId, FileId = d.FileId?.ToString(), d.Stripped
        })
    }),
    References = index.References.Select(r => new
    {
        Source = r.Source.Path + (r.FromMetadata ? ".meta" : ""),
        SourceFileId = r.SourceFileId?.ToString(), r.Line, r.PropertyPath,
        r.Guid, FileId = r.FileId?.ToString(), r.Type,
        Status = r.Status.ToString(), Target = r.Target?.Path,
        TargetClassId = r.TargetDocument?.ClassId
    })
};
using var output = File.Open(args[1], FileMode.CreateNew, FileAccess.Write);
JsonSerializer.Serialize(output, report, new JsonSerializerOptions { WriteIndented = true });
Console.WriteLine($"{index.Assets.Count} assets, {index.References.Count} references, {index.Diagnostics.Count} diagnostics.");
foreach (var group in index.References.GroupBy(r => r.Status))
    Console.WriteLine($"{group.Key}: {group.Count()}");
return index.Diagnostics.Count != 0 || index.References.Any(r =>
    r.Status is ReferenceStatus.MissingGuid or ReferenceStatus.MissingFileId
        or ReferenceStatus.AmbiguousGuid or ReferenceStatus.Invalid) ? 1 : 0;
