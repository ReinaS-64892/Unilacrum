// SPDX-License-Identifier: AGPL-3.0-or-later
using Assimp;

namespace Unilacrum.Prefabs;

/// <summary>One importer can handle several formats. Extensions include the leading period.</summary>
public interface IModelImportBackend
{
    string Name { get; }
    IReadOnlyCollection<string> Extensions { get; }
    SceneDocument Import(string file);
}

/// <summary>Use the first registered backend for the format, or request one by name.</summary>
public sealed class ModelImporter
{
    private readonly IModelImportBackend[] backends;

    public ModelImporter(params IModelImportBackend[] backends)
    {
        this.backends = backends.Length == 0 ? [new AssimpModelBackend(), new UfbxBackend()] : backends.ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var backend in this.backends)
            if (backend == null || string.IsNullOrWhiteSpace(backend.Name) || !names.Add(backend.Name))
                throw new ArgumentException("Each import backend must have a unique name.", nameof(backends));
    }

    public SceneDocument Import(string file, string? backend = null)
    {
        string extension = Path.GetExtension(file);
        var selected = backends.FirstOrDefault(b =>
            (backend == null || string.Equals(backend, b.Name, StringComparison.OrdinalIgnoreCase)) &&
            b.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
        if (selected == null)
            throw new NotSupportedException($"No {backend ?? "registered"} importer for '{extension}'.");
        // Never silently reinterpret an unsupported or corrupt input with another reader.
        var document = selected.Import(file);
        document.Validate();
        return document;
    }
}

public sealed class AssimpModelBackend : IModelImportBackend
{
    public string Name => "assimp";
    public IReadOnlyCollection<string> Extensions { get; } = Array.AsReadOnly(new[] { ".fbx", ".obj", ".dae" });

    public SceneDocument Import(string file)
    {
        var extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension == ".fbx") return FbxModel.ImportStatic(file);
        if (extension is not (".obj" or ".dae")) throw new NotSupportedException("Expected FBX, OBJ or Collada.");
        using var input = File.OpenRead(file);
        using var context = new AssimpContext();
        var scene = context.ImportFileFromStream(input,
            PostProcessSteps.Triangulate | PostProcessSteps.GenerateNormals, extension.Substring(1));
        // Preserve the root: Collada stores its unit and up-axis conversion there.
        return FbxModel.Project(scene, scene.RootNode, Path.GetFileNameWithoutExtension(file),
            units: 1, importNormals: true, importTangents: true, sortChildren: false, fbx: false);
    }
}
