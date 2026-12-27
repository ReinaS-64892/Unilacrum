// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Generic;
using System.IO;

namespace Unilacrum.Importers
{
    /// <summary>Imports an asset that a PrefabInstance can use as its source.</summary>
    /// <remarks>
    /// The host registers trusted implementations explicitly. A ScenePackage stream
    /// keeps the contract independent of runtime assemblies and protobuf versions.
    /// </remarks>
    public interface IPrefabImporter
    {
        /// <summary>File extensions, including their leading dot. Matched case-insensitively.</summary>
        IReadOnlyCollection<string> Extensions { get; }

        /// <summary>
        /// Write one .ulac prefab template to the caller-owned stream and leave it open.
        /// Preserve the context's asset GUID. Use its allocator for scripted source IDs.
        /// Use external references for subassets. Do not apply per-instance overrides.
        /// </summary>
        void Import(PrefabImportContext context, Stream destination);
    }
}
