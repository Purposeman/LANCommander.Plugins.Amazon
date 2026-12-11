namespace LANCommander.Amazon.Paths;

/// <summary>
/// Paths inside a game, as Amazon writes them: <c>\</c> and <c>/</c> mixed in the same path
/// (<c>Textures\spago\C/3130.m4b</c>). Everything here works on paths normalized to <c>/</c>.
/// </summary>
public static class GamePath
{
    /// <summary>
    /// Turns every separator into <c>/</c>, drops <c>./</c> segments, empty segments and a leading
    /// slash. Returns an empty string for the game root.
    /// </summary>
    /// <exception cref="ArgumentException">The path climbs out of the game folder with <c>..</c>.</exception>
    public static string Normalize(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var segments = new List<string>();

        foreach (var segment in path.Replace('\\', '/').Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
                continue;

            if (segment == "..")
                throw new ArgumentException($"The path leaves the game folder: {path}", nameof(path));

            segments.Add(segment);
        }

        return string.Join('/', segments);
    }

    /// <summary>The same path with Windows separators, for scripts and registry values.</summary>
    public static string ToWindows(string normalizedPath) => normalizedPath.Replace('/', '\\');

    /// <summary>The folder part of a normalized path, or an empty string at the root.</summary>
    public static string GetDirectory(string normalizedPath)
    {
        var slash = normalizedPath.LastIndexOf('/');

        return slash < 0 ? "" : normalizedPath[..slash];
    }
}
