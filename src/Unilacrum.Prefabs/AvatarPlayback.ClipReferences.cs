// SPDX-License-Identifier: AGPL-3.0-or-later
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

/// <summary>Why an AnimatorState or BlendTree could not resolve a clip pointer.</summary>
public enum MotionReferenceError { MissingAsset, ReferenceTypeMismatch }

/// <summary>Original source object and target of a motion left empty during playback import.</summary>
public readonly record struct UnresolvedMotion(string OwnerGuid, long OwnerId, string AssetGuid, long FileId,
    int? ReferenceType, MotionReferenceError Reason);

internal sealed partial class AvatarPlayback
{
    internal Func<string, (SceneDocument Scene, FbxObjectIds Ids)>? ModelSource { get; init; }
    internal Func<string, string, ObjectSnapshot?>? FallbackClip { get; init; }
    internal Func<string, bool>? MissingMotionAsset { get; init; }
    internal Action<UnresolvedMotion>? MissingMotion { get; init; }

    string AssetPath(string path)
    {
        string relative = Path.GetRelativePath(assets, path).Replace('\\', '/');
        return relative.StartsWith("../Packages/", StringComparison.Ordinal) ? relative[3..] : "Assets/" + relative;
    }

    // Check every pointer before consulting the shared clip cache. A native .anim
    // and an imported FBX clip can both have fileID 7400000.
    Id MotionTarget(Id owner, V? pointer)
    {
        var id = Pointer(pointer, owner.Guid);
        if (pointer == null || id.Local == 0) return id;
        int? type = Field(pointer, "type") == null ? null : Int(pointer, "type");
        bool found = files.TryGetValue(id.Guid, out var path);
        var extension = Path.GetExtension(path)?.ToLowerInvariant();
        bool mismatch = (type, extension) is (2, ".fbx") or (3, ".anim");
        if (!mismatch && (PrepareExternalClip(id) || found)) return id;

        // Import errors and unknown subasset IDs are never recovered as empty clips.
        var reason = mismatch ? MotionReferenceError.ReferenceTypeMismatch : MotionReferenceError.MissingAsset;
        if (MissingMotion == null || !Guid.TryParseExact(id.Guid, "N", out var guid) ||
            guid == Guid.Empty || owner.Guid == id.Guid ||
            id.Local != 7400000 && (found || MissingMotionAsset?.Invoke(id.Guid) != true))
            throw new InvalidDataException($"Unresolved motion {id.Guid}:{id.Local} (type {type}, {reason}).");
        MissingMotion(new(owner.Guid, owner.Local, id.Guid, id.Local, type, reason));
        // Only the in-memory controller document is changed. A second traversal
        // of the same state must see the empty motion without reporting it twice.
        pointer["fileID"].Scalar = "0";
        return default;
    }

    bool PrepareExternalClip(Id id, bool required = true)
    {
        if (keys.ContainsKey(id)) return true;
        string key = "AvatarClip." + keys.Count;
        ObjectSnapshot? clip;
        if (files.TryGetValue(id.Guid, out var path))
        {
            if (!path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return false;
            if (ModelSource == null) throw new NotSupportedException("Missing model source for FBX clip.");
            var (scene, ids) = ModelSource(id.Guid);
            var source = ids.FindClip(scene.Animations, id.Local);
            if (source == null && required)
                throw new InvalidDataException($"Missing animation clip in {path} ({id.Local}).");
            clip = source == null ? null : ProjectModelClip(key, AssetPath(path), scene, source);
        }
        else clip = id.Local == 7400000 ? FallbackClip?.Invoke(id.Guid, key) : null;
        if (clip == null) return false;
        keys.Add(id, (key, "AnimationClip"));
        // A host-supplied proxy may carry only the clip identity.
        looping[id] = clip.Fields.Any(f => f.Name == "loop" && f.GetValue<bool>());
        root.AddSnapshot(clip);
        return true;
    }
}
