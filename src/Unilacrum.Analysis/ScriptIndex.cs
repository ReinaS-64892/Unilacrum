// SPDX-License-Identifier: AGPL-3.0-or-later
namespace Unilacrum.Analysis;

// Bind DLL subassets only with a mapping obtained from the project. A DLL GUID alone
// cannot distinguish multiple MonoScripts in the same plugin.
public sealed record ScriptBinding(string Guid, long FileId, string Assembly, string Name);
public enum MatchStatus { SourceFile, Binding, NeedsBinding, Ambiguous, NoType, MissingBindingTarget, ClassIdentifier, UniqueSourceCandidate }
public sealed record ScriptMatch(MatchStatus Status, TypeSchema? Component);

public sealed partial class ScriptIndex
{
    private readonly ILookup<string, TypeSchema> types;
    private readonly ILookup<(string, long), ScriptBinding> bindings;
    private readonly ILookup<(string, long), ScriptBinding> identifiers;

    public ScriptIndex(AnalysisResult analysis, IEnumerable<ScriptBinding>? bindings = null)
        : this(analysis, bindings, []) { }

    public ScriptIndex(AnalysisResult analysis, IEnumerable<ScriptBinding>? bindings,
        IEnumerable<ScriptBinding> classIdentifiers)
    {
        dataTypes = analysis.DataTypes.ToLookup(t => (t.Assembly, TypeKey(t.Name)));
        types = analysis.Components.Where(t => t.Guid != null).ToLookup(t => t.Guid!, StringComparer.OrdinalIgnoreCase);
        this.bindings = Index(bindings ?? []);
        identifiers = Index(classIdentifiers);

        static ILookup<(string, long), ScriptBinding> Index(IEnumerable<ScriptBinding> items) =>
            items.Select(b => b with { Guid = b.Guid.ToLowerInvariant() }).Distinct().ToLookup(b => (b.Guid, b.FileId));
    }

    public ScriptMatch Resolve(string guid, long fileId)
    {
        var candidates = types[guid].ToList();
        var key = (guid.ToLowerInvariant(), fileId);
        var exact = bindings[key].ToArray();
        if (exact.Length > 1) return new(MatchStatus.Ambiguous, null);
        if (exact.Length == 1)
        {
            var matches = candidates.Where(c => c.Assembly == exact[0].Assembly && c.Name == exact[0].Name).ToArray();
            return matches.Length switch
            {
                1 => new(MatchStatus.Binding, matches[0]),
                0 => new(MatchStatus.MissingBindingTarget, null),
                _ => new(MatchStatus.Ambiguous, null)
            };
        }
        if (candidates.Count == 0) return new(MatchStatus.NoType, null);
        bool metadata = candidates.All(c => c.Origin == Origin.Metadata);
        bool source = fileId == 11500000 && candidates.All(c => c.Origin == Origin.Source);
        if (source)
        {
            var named = candidates.Where(c => c.Name.Split('.').Last() == Path.GetFileNameWithoutExtension(c.Path)).ToArray();
            if (named.Length == 1) return new(MatchStatus.SourceFile, named[0]);
            if (named.Length > 1) return new(MatchStatus.Ambiguous, null);
        }
        if (fileId != 0 && (metadata || source))
        {
            var hints = identifiers[key].Take(2).ToArray();
            if (hints.Length > 1) return new(MatchStatus.Ambiguous, null);
            if (hints.Length == 1)
            {
                var matches = candidates.Where(c => c.Assembly == hints[0].Assembly && c.Name == hints[0].Name).ToArray();
                if (matches.Length > 1) return new(MatchStatus.Ambiguous, null);
                if (matches.Length == 1) return new(MatchStatus.ClassIdentifier, matches[0]);
                return new(MatchStatus.NeedsBinding, null);
            }
        }
        if (source && candidates.Count > 1) return new(MatchStatus.Ambiguous, null);
        if (source && candidates[0].UniqueSourceCandidate)
            return new(MatchStatus.UniqueSourceCandidate, candidates[0]);
        return new(MatchStatus.NeedsBinding, null);
    }
}
