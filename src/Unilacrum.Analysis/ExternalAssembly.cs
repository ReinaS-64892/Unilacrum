// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;

namespace Unilacrum.Analysis;

// Only managed plugins within caller-selected scopes. No Assembly.Load, IL or execution.
internal sealed class ExternalAssembly : IDisposable
{
    private readonly AssemblyMetadata metadata;
    public string Name { get; }
    public string Path { get; }
    public Version Version { get; }
    public string[] References { get; }
    public PortableExecutableReference Reference { get; }
    public Dictionary<int, List<string>> FormerNames { get; } = [];
    public HashSet<int> NonSerialized { get; } = [];

    public static bool Reserved(string name) =>
        name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Microsoft.Unity", StringComparison.OrdinalIgnoreCase);

    public ExternalAssembly(string root, string relative)
    {
        Path = relative;
        if (Reserved(System.IO.Path.GetFileNameWithoutExtension(relative)))
            throw new InvalidDataException("Unity libraries are excluded.");
        using var stream = File.OpenRead(System.IO.Path.Combine(root, relative));
        var module = ModuleMetadata.CreateFromStream(stream, PEStreamOptions.PrefetchMetadata | PEStreamOptions.LeaveOpen);
        try
        {
            var reader = module.GetMetadataReader();
            if (!reader.IsAssembly || reader.AssemblyFiles.Any(h => reader.GetAssemblyFile(h).ContainsMetadata))
                throw new InvalidDataException("Expected a single-module managed assembly.");
            Name = reader.GetString(reader.GetAssemblyDefinition().Name);
            if (Reserved(Name)) throw new InvalidDataException("Unity libraries are excluded.");
            Version = reader.GetAssemblyDefinition().Version;
            References = reader.AssemblyReferences
                .Select(h => reader.GetString(reader.GetAssemblyReference(h).Name))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
            // NonSerializedAttribute is encoded as a field flag in CLI metadata.
            const int NotSerialized = 0x0080;
            foreach (var handle in reader.FieldDefinitions)
            {
                var token = MetadataTokens.GetToken(handle);
                var field = reader.GetFieldDefinition(handle);
                if (((int)field.Attributes & NotSerialized) != 0) NonSerialized.Add(token);
                // Missing attribute assemblies leave Roslyn's ConstructorArguments empty.
                // Decode only the documented single-string attribute on the selected plugin.
                foreach (var attributeHandle in field.GetCustomAttributes())
                {
                    var attribute = reader.GetCustomAttribute(attributeHandle);
                    if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
                    var constructor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                    if (constructor.Parent.Kind != HandleKind.TypeReference) continue;
                    var type = reader.GetTypeReference((TypeReferenceHandle)constructor.Parent);
                    if (!reader.StringComparer.Equals(type.Namespace, "UnityEngine.Serialization") ||
                        !reader.StringComparer.Equals(type.Name, "FormerlySerializedAsAttribute")) continue;
                    var blob = reader.GetBlobReader(attribute.Value);
                    if (blob.ReadUInt16() != 1 || blob.ReadSerializedString() is not string oldName) continue;
                    if (!FormerNames.TryGetValue(token, out var names)) FormerNames[token] = names = [];
                    names.Add(oldName);
                }
            }
            metadata = AssemblyMetadata.Create(module);
            Reference = metadata.GetReference(filePath: relative);
        }
        catch
        {
            module.Dispose();
            throw;
        }
    }

    public void Dispose() => metadata.Dispose();
}
