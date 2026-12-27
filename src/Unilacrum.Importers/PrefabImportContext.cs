// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;

namespace Unilacrum.Importers
{
    /// <summary>One source asset and its local ID space. Do not reuse across imports.</summary>
    public sealed class PrefabImportContext
    {
        readonly Dictionary<(string Type, string Key), int> occurrences = new();
        readonly HashSet<long> allocated = new();

        public string SourcePath { get; }
        public string AssetGuid { get; }

        public PrefabImportContext(string sourcePath, string assetGuid)
        {
            if (!Guid.TryParseExact(assetGuid, "N", out var guid) || guid == Guid.Empty)
                throw new ArgumentException("Expected a nonzero asset GUID.", nameof(assetGuid));
            SourcePath = Path.GetFullPath(sourcePath);
            AssetGuid = assetGuid;
        }

        long Allocate(string type, string key)
        {
            occurrences.TryGetValue((type, key), out int index);
            occurrences[(type, key)] = checked(index + 1);
            long id = ImportedObjectIds.FileId(type, key, index);
            if (id == 0 || !allocated.Add(id)) throw new InvalidDataException("Imported fileID collision.");
            return id;
        }

        /// <summary>Use the identifier supplied to AddObjectToAsset and the serialized root name.</summary>
        public Node AddRoot(string identifier, string name) => new(this, identifier + "/" + name);

        public long AddSubAsset(string identifier, string type) => Allocate(type, identifier);
        public long AddScriptableObject(string identifier) => AddSubAsset(identifier, "MonoBehaviour");

        /// <summary>Register children and components in source order, including duplicates.</summary>
        public sealed class Node
        {
            readonly PrefabImportContext context;
            readonly string path;
            public long GameObject { get; }
            public long Transform { get; }
            public string SceneId => FormattableString.Invariant($"unity:{GameObject}:{Transform}");

            internal Node(PrefabImportContext context, string path)
            {
                this.context = context;
                this.path = path;
                GameObject = context.Allocate("GameObject", path);
                Transform = AddComponent("Transform");
            }

            public Node AddChild(string name) => new(context, path + "/" + name);
            public long AddComponent(string type) => context.Allocate(type, path + "/" + type);
            public long AddBehaviour(string fullName) => context.Allocate("MonoBehaviour", path + "/MonoBehaviour-" + fullName);
        }
    }
}
