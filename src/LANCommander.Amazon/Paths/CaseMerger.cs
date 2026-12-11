namespace LANCommander.Amazon.Paths;

/// <summary>Folders that differ only in letter case, and the spelling they were merged into.</summary>
/// <param name="Parent">The folder they are in, normalized; empty at the game root.</param>
/// <param name="Chosen">The spelling every path now uses.</param>
/// <param name="Merged">The other spellings that were found.</param>
public sealed record CaseConflict(string Parent, string Chosen, IReadOnlyList<string> Merged);

/// <summary>
/// Windows doesn't care about letter case, so a game can ship <c>Win64/</c> and <c>win64/</c> and
/// mean one folder. On Linux they would be two. This picks one spelling per folder – the first one
/// met, in the order the paths are given – and rewrites every path to it.
/// File names are left alone; only folders are merged.
/// </summary>
public sealed class CaseMerger
{
    // (parent folder, lower-case name) → spelling chosen
    private readonly Dictionary<(string Parent, string Key), string> _chosen = new();
    private readonly Dictionary<(string Parent, string Key), SortedSet<string>> _others = new();

    /// <summary>Rewrites a normalized path to the folder spellings chosen so far.</summary>
    public string Merge(string normalizedPath)
    {
        var segments = normalizedPath.Split('/');
        var parent = "";

        // Every segment but the last is a folder.
        for (var i = 0; i < segments.Length - 1; i++)
        {
            var key = (parent, segments[i].ToLowerInvariant());

            if (_chosen.TryGetValue(key, out var chosen))
            {
                if (!string.Equals(chosen, segments[i], StringComparison.Ordinal))
                {
                    if (!_others.TryGetValue(key, out var others))
                        _others[key] = others = new SortedSet<string>(StringComparer.Ordinal);

                    others.Add(segments[i]);
                    segments[i] = chosen;
                }
            }
            else
            {
                _chosen[key] = segments[i];
            }

            parent = parent.Length == 0 ? segments[i] : $"{parent}/{segments[i]}";
        }

        return string.Join('/', segments);
    }

    /// <summary>Every folder that was found under more than one spelling.</summary>
    public IReadOnlyList<CaseConflict> Conflicts =>
        _others
            .Select(pair => new CaseConflict(pair.Key.Parent, _chosen[pair.Key], pair.Value.ToList()))
            .OrderBy(conflict => conflict.Parent, StringComparer.Ordinal)
            .ThenBy(conflict => conflict.Chosen, StringComparer.Ordinal)
            .ToList();
}
