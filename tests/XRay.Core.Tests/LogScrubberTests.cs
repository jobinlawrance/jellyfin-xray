using XRay.Core.Diagnostics;

namespace XRay.Core.Tests;

public sealed class LogScrubberTests
{
    private static readonly string[] Log =
    [
        "[2026-12-25 16:55:07.900 -06:00] [INF] [3] Emby.Server.Implementations.Session.SessionManager: User \"alice\" started playback of '\"Bad Monkey\"' (\"Jellyfin Web\" \"12.4.0\")",
        "[2026-12-25 16:55:08.084 -06:00] [INF] [3] Emby.Server.Implementations.ScheduledTasks.TaskManager: \"Analyse titles for X-Ray\" Failed after 0 minute(s) and 0 seconds",
        "[2026-12-25 16:55:08.262 -06:00] [ERR] [13] Jellyfin.Api.Middleware.ExceptionMiddleware: Error processing request. URL \"GET\" \"/XRay/Titles\".",
        "System.MissingMethodException: Method not found: 'System.String MediaBrowser.Controller.Entities.Video.get_PrimaryVersionId()'.",
        "   at Jellyfin.Plugin.XRay.Analysis.TitleVersions.MainVersionOf(ILibraryManager libraryManager, Video item)",
        "[2026-12-25 16:56:00.000 -06:00] [ERR] [9] Jellyfin.Plugin.XRay.Analysis.AnalysisTask: Could not analyse \"/media/tv/Bad Monkey (2024)/S01E04.mkv\"",
        "System.IO.IOException: Could not read 'D:\\Films\\Bad Monkey (2024)\\S01E04.mkv' for alice@example.com",
        "[2026-12-25 16:57:00.000 -06:00] [ERR] [9] Emby.Server.Implementations.IO.LibraryMonitor: Permission error for Directory watcher: \"/media/music\"",
        "[2026-12-25 16:58:00.000 -06:00] [WRN] [9] Jellyfin.Plugin.XRay.Analysis.AnalysisTask: The GPU could not be used, recognising faces on the CPU: see https://example.org/a/b (exit code 1)",
    ];

    [Fact]
    public void OnlyXRaysWarningsAndErrorsAreKept()
    {
        var problems = LogScrubber.RecentProblems(Log, 10);

        Assert.Equal(3, problems.Count);
        Assert.StartsWith("[2026-12-25 16:55:08.262 -06:00] [ERR]", problems[0]);
        Assert.Contains("Method not found: 'System.String MediaBrowser.Controller.Entities.Video.get_PrimaryVersionId()'", problems[0]);
        Assert.Contains("at Jellyfin.Plugin.XRay.Analysis.TitleVersions.MainVersionOf", problems[0]);
        Assert.Contains("URL \"GET\" \"/XRay/Titles\"", problems[0]);
        Assert.DoesNotContain(problems, p => p.Contains("music", StringComparison.Ordinal));
    }

    [Fact]
    public void TitlesNamesAndPathsAreHidden()
    {
        var text = string.Join('\n', LogScrubber.RecentProblems(Log, 10));

        Assert.DoesNotContain("Bad Monkey", text);
        Assert.DoesNotContain("alice", text);
        Assert.DoesNotContain("/media", text);
        Assert.DoesNotContain("Films", text);
        Assert.Contains("Could not analyse \"<hidden>\"", text);
        Assert.Contains("https://example.org/a/b", text);
    }

    [Fact]
    public void OnlyTheLastOnesAreKept()
    {
        var problems = LogScrubber.RecentProblems(Log, 1);

        Assert.Single(problems);
        Assert.Contains("GPU could not be used", problems[0]);
    }

    [Theory]
    [InlineData("in /src/XRay.Core/Faces/OnnxFaceAnalyzer.cs:line 42", "in <hidden> 42")]
    [InlineData("from \"/config/data/xray/models\"", "from \"<hidden>\"")]
    [InlineData("loaded \"XRay.Core, Version=0.1.11.0, Culture=neutral\"", "loaded \"XRay.Core, Version=0.1.11.0, Culture=neutral\"")]
    [InlineData("C:\\ProgramData\\Jellyfin\\Server\\plugins\\X-Ray_0.1.13.10 is missing", "<hidden> is missing")]
    [InlineData("\\\\nas\\films\\a.mkv", "<hidden>")]
    [InlineData("12.4.0 on 1/2 of the cores", "12.4.0 on 1/2 of the cores")]
    public void Scrubs(string text, string expected) => Assert.Equal(expected, LogScrubber.Scrub(text));
}
