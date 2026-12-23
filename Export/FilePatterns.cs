namespace CodexEngine.Export;

/// <summary>
/// Files by patterns, as the rules in codex.project.json name them: <c>*</c> and <c>?</c> within a name, <c>**</c> over folders, a slash at the end for
/// all of a folder. A pattern with no slash is a file's name in any folder, one with a slash starts at the top. Capitals are not told apart.
/// </summary>
public sealed class FilePatterns(params IEnumerable<string> patterns)
{
    readonly string[] patterns = patterns.Select(p => p.Trim().Replace('\\', '/')).Where(p => p.Length > 0).Select(Whole).ToArray();

    public bool Any => patterns.Length > 0;
    public IReadOnlyList<string> All => patterns;

    static string Whole(string pattern)
    {
        if (pattern.EndsWith('/')) pattern += "**";
        if (pattern.StartsWith("./")) return pattern[2..];
        return pattern.StartsWith('/') ? pattern[1..] : pattern.Contains('/') ? pattern : "**/" + pattern;
    }

    /// <param name="path">From the folder the patterns are for, with slashes.</param>
    public bool Match(string path)
    {
        foreach (string pattern in patterns) if (Match(pattern, path)) return true;
        return false;
    }

    public static bool Match(ReadOnlySpan<char> pattern, ReadOnlySpan<char> path)
    {
        while (pattern.Length > 0)
        {
            if (pattern.StartsWith("**"))
            {
                var rest = pattern[2..];
                if (rest.Length == 0) return true;
                // ("**/" is also no folder at all)
                if (rest[0] == '/')
                {
                    rest = rest[1..];
                    if (Match(rest, path)) return true;
                    for (int i = 0; i < path.Length; i++) if (path[i] == '/' && Match(rest, path[(i + 1)..])) return true;
                    return false;
                }
                for (int i = 0; i <= path.Length; i++) if (Match(rest, path[i..])) return true;
                return false;
            }
            if (pattern[0] == '*')
            {
                for (int i = 0; ; i++)
                {
                    if (Match(pattern[1..], path[i..])) return true;
                    if (i == path.Length || path[i] == '/') return false;
                }
            }
            if (path.Length == 0 || (pattern[0] == '?' ? path[0] == '/' : char.ToUpperInvariant(pattern[0]) != char.ToUpperInvariant(path[0]))) return false;
            pattern = pattern[1..]; path = path[1..];
        }
        return path.Length == 0;
    }
}
