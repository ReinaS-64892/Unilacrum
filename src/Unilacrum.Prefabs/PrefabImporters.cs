// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum.Importers;

namespace Unilacrum.Prefabs;

/// <summary>Explicit, per-host registrations for additional prefab source formats.</summary>
public sealed class PrefabImporters
{
    readonly Dictionary<string, IPrefabImporter> formats = new(StringComparer.OrdinalIgnoreCase);

    public PrefabImporters(params IPrefabImporter[] importers)
    {
        foreach (var importer in importers)
        {
            ArgumentNullException.ThrowIfNull(importer);
            if (importer.Extensions.Count == 0)
                throw new ArgumentException("An importer needs at least one extension.", nameof(importers));
            foreach (var extension in importer.Extensions)
                if (string.IsNullOrWhiteSpace(extension) || !extension.StartsWith('.') ||
                    Path.GetExtension("source" + extension) != extension ||
                    extension.Equals(".prefab", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".fbx", StringComparison.OrdinalIgnoreCase) ||
                    !formats.TryAdd(extension, importer))
                    throw new ArgumentException("Invalid, reserved or duplicate prefab extension.", nameof(importers));
        }
    }

    public bool Supports(string path) => formats.ContainsKey(Path.GetExtension(path));

    public SceneDocument Import(string path, string assetGuid)
    {
        if (!formats.TryGetValue(Path.GetExtension(path), out var importer))
            throw new NotSupportedException("No registered prefab importer for this file.");
        using var output = new MemoryStream();
        importer.Import(new PrefabImportContext(path, assetGuid), output);
        output.Position = 0;
        var scene = ScenePackage.Read(output, ScenePackage.AvatarSceneLimit);
        if (!string.Equals(scene.AssetGuid, assetGuid, StringComparison.OrdinalIgnoreCase) ||
            scene.PrefabInstances.Count != 0 || scene.Roots.Count() != 1)
            throw new InvalidDataException("The importer must return one expanded prefab with the source GUID.");
        var ids = new HashSet<long> { 0 };
        foreach (var node in scene.Nodes)
            if (node.UnityIds() is not { } pair || !ids.Add(pair.GameObject) || !ids.Add(pair.Transform) ||
                node.Components.Any(component => !ids.Add(component.FileId)))
                throw new InvalidDataException("The importer must supply unique, nonzero source file IDs.");
        return scene;
    }
}
