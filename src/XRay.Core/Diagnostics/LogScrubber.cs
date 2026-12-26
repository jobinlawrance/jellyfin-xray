using System.Text.RegularExpressions;

namespace XRay.Core.Diagnostics;

/// <summary>
/// Picks X-Ray's warnings and errors out of Jellyfin's log for a bug report, without what people watch or who they are:
/// quoted text (titles, names, paths) and paths are replaced.
/// </summary>
public static partial class LogScrubber
{
    /// <summary>What replaces anything personal.</summary>
    public const string Hidden = "<hidden>";

    private const int MaxLinesPerEntry = 30;

    /// <summary>
    /// The last <paramref name="max"/> warnings and errors that mention X-Ray, oldest first, scrubbed. Each is the log
    /// line with the lines after it that belong to it, such as a stack trace.
    /// </summary>
    public static IReadOnlyList<string> RecentProblems(IEnumerable<string> lines, int max)
    {
        var found = new List<string>();
        List<string>? entry = null;
        foreach (var line in lines)
        {
            if (EntryStart().IsMatch(line))
            {
                Keep(entry, found);
                entry = [line];
            }
            else if (entry is not null && entry.Count < MaxLinesPerEntry)
            {
                entry.Add(line);
            }
        }

        Keep(entry, found);
        return found.Skip(Math.Max(0, found.Count - max)).ToList();
    }

    /// <summary>Replaces quoted text, paths and email addresses, keeping what says where in X-Ray something failed.</summary>
    public static string Scrub(string text)
    {
        text = DoubleQuoted().Replace(text, m => IsSafe(m.Groups[1].Value) ? m.Value : $"\"{Hidden}\"");
        text = SingleQuotedPath().Replace(text, $"'{Hidden}'");
        text = WindowsPath().Replace(text, Hidden);
        text = UnixPath().Replace(text, Hidden);
        return Email().Replace(text, Hidden);
    }

    private static void Keep(List<string>? entry, List<string> found)
    {
        if (entry is null || !Problem().IsMatch(entry[0]))
        {
            return;
        }

        var text = string.Join('\n', entry).TrimEnd();
        if (text.Contains("XRay", StringComparison.Ordinal) || text.Contains("X-Ray", StringComparison.Ordinal))
        {
            found.Add(Scrub(text));
        }
    }

    // X-Ray's own addresses, task and types, and HTTP methods, which say what failed and are never personal.
    private static bool IsSafe(string quoted)
        => quoted.StartsWith("/XRay/", StringComparison.Ordinal)
            || quoted is "GET" or "POST" or "PUT" or "DELETE" or "Analyse titles for X-Ray"
            || XRayName().IsMatch(quoted);

    [GeneratedRegex(@"^\[\d{4}-\d\d-\d\d [\d:.]+ [+-]\d\d:\d\d\] \[[A-Z]{3}\]")]
    private static partial Regex EntryStart();

    [GeneratedRegex(@"^\[[^\]]+\] \[(WRN|ERR|FTL)\]")]
    private static partial Regex Problem();

    [GeneratedRegex("\"([^\"\\n]*)\"")]
    private static partial Regex DoubleQuoted();

    [GeneratedRegex(@"^(Jellyfin\.Plugin\.)?XRay(\.[\w.]+)?(, Version=[\d.]+.*)?$")]
    private static partial Regex XRayName();

    [GeneratedRegex(@"'[^'\n]*[/\\][^'\n]*'")]
    private static partial Regex SingleQuotedPath();

    [GeneratedRegex(@"(\b[A-Za-z]:\\|\\\\)[^\s""'<>|]*")]
    private static partial Regex WindowsPath();

    // At least two parts, and not inside a web address (https://...) or after another path character.
    [GeneratedRegex(@"(?<![\w:/.\\])/(?!XRay/)[^\s""'<>/]+/[^\s""'<>]*")]
    private static partial Regex UnixPath();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+\.[\w.-]+")]
    private static partial Regex Email();
}
