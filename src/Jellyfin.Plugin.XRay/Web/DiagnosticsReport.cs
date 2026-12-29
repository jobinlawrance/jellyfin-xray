using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using Jellyfin.Plugin.XRay.Analysis;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using XRay.Core;
using XRay.Core.Diagnostics;
using XRay.Core.Faces;
using XRay.Core.Selection;
using XRay.Core.Media;
using XRay.Core.Models;

namespace Jellyfin.Plugin.XRay.Web;

/// <summary>
/// What an admin pastes into a bug report: versions, system, settings, how far the analysis got, and X-Ray's recent
/// warnings and errors. Nothing leaves the server unless the admin copies it, and no title, name or path is in it.
/// </summary>
public class DiagnosticsReport(
    IServerApplicationHost host,
    IServerConfigurationManager serverConfiguration,
    IMediaEncoder mediaEncoder,
    AnalysisStatus status,
    LibraryOverview overview,
    TmdbKey tmdbKey,
    IHttpClientFactory httpClientFactory)
{
    private const int MaxProblems = 20;
    private const int LogFiles = 3;

    public async Task<string> BuildAsync(CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var settings = Plugin.Settings;
        var plugin = typeof(Plugin).Assembly.GetName().Version!;
        var paths = serverConfiguration.ApplicationPaths;
        var xray = Path.Combine(paths.DataPath, "xray");

        text.AppendLine("### X-Ray diagnostics").AppendLine();
        Line(text, "X-Ray", $"{plugin.ToString(3)} (build for Jellyfin {(plugin.Revision >= 10 ? "12" : "10.11")})");
        Line(text, "Jellyfin", host.ApplicationVersionString);
        Line(text, "System", $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}), {RuntimeInformation.FrameworkDescription}, {Environment.ProcessorCount} cores{(File.Exists("/.dockerenv") ? ", Docker" : string.Empty)}");
        Line(text, "Web player", await WebPlayerAsync(cancellationToken).ConfigureAwait(false));
        Line(text, "ffmpeg", Try(() => mediaEncoder.EncoderVersion?.ToString() ?? "unknown"));
        Line(text, "Libraries chosen", settings.LibraryIds.Length.ToString(CultureInfo.InvariantCulture));
        Line(text, "Use the GPU", $"{YesNo(settings.UseGpu)}; Jellyfin's hardware acceleration: {Try(() => serverConfiguration.GetEncodingOptions().HardwareAccelerationType.ToString())}");
        Line(text, "GPUs", Try(Gpus));
        Line(text, "NVIDIA GPU support", Try(() => Nvidia(xray)));
        Line(text, "Apple GPU support", $"possible here: {YesNo(CoreMLSupport.IsSupported)}");
        Line(text, "Intel GPU support", $"possible here: {YesNo(OpenVinoStore.IsSupported)}; downloaded: {YesNo(Directory.Exists(Path.Combine(xray, "models")) && Directory.EnumerateDirectories(Path.Combine(xray, "models"), "openvino-*").Any())}");
        Line(text, "Face models downloaded", YesNo(Directory.Exists(Path.Combine(xray, "models")) && Directory.EnumerateFiles(Path.Combine(xray, "models"), "*.onnx").Any()));
        Line(text, "TMDB key", string.IsNullOrWhiteSpace(settings.TmdbKey) ? (tmdbKey.Find(settings) is null ? "none" : "from the TMDb plugin") : "in X-Ray's settings");
        Line(text, "TMDb plugin's cast limit", Try(() => CastLimit(paths.PluginConfigurationsPath)));
        Line(text, "Minimum confidence", settings.MinConfidence.ToString(CultureInfo.InvariantCulture));
        Line(text, "While someone is watching", settings.WhileWatching == WatchingMode.Pause ? "pause" : "slow down");
        Line(text, "Voices (beta)", settings.UseVoices ? "on" : "off");
        Line(text, "Keep analysis data", settings.KeepAnalysisData ? "on" : "off");
        Line(text, "Keep frames", settings.KeepFrames ? "on" : "off");
        Line(text, "Improvements", $"level {Improvements.Current}, analysing again agreed up to {settings.ApprovedLevel}");
        Line(text, "Rules", $"skip {settings.SkipTitleIds.Length} titles, {settings.SkipTags.Length} tags and {settings.SkipGenres.Length} genres; voice only {settings.VoiceOnlyTitleIds.Length} titles, {settings.VoiceOnlyTags.Length} tags and {settings.VoiceOnlyGenres.Length} genres");
        Line(text, "Titles", await TryAsync(() => TitlesAsync(cancellationToken)).ConfigureAwait(false));
        Line(text, "Analysis", Run());

        text.AppendLine().AppendLine("Recent X-Ray warnings and errors (titles, names and paths are hidden):").AppendLine();
        var problems = Try(() => LogScrubber.RecentProblems(LogLines(paths.LogDirectoryPath), MaxProblems), out var error);
        text.AppendLine("```text");
        if (problems is null)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"The log could not be read: {error}");
        }
        else if (problems.Count == 0)
        {
            text.AppendLine("None.");
        }
        else
        {
            foreach (var problem in problems)
            {
                text.AppendLine(problem);
            }
        }

        return text.AppendLine("```").ToString();
    }

    private static void Line(StringBuilder text, string name, string value)
        => text.AppendLine(CultureInfo.InvariantCulture, $"- **{name}:** {value}");

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string Nvidia(string xray)
    {
        if (NvidiaGpus.Find() is not { } card)
        {
            return "no NVIDIA card found";
        }

        var models = Path.Combine(xray, "models");
        var downloaded = Directory.Exists(models) && Directory.EnumerateDirectories(models, "cuda-*").Any(path => !path.EndsWith(".tmp", StringComparison.Ordinal));
        return $"driver {card.Driver ?? "unknown"}; {card.Problem ?? "usable"}; downloaded: {YesNo(downloaded)}";
    }

    /// <summary>Whether the overlay script reached the web page Jellyfin serves, which "no X-Ray button" reports need.</summary>
    private async Task<string> WebPlayerAsync(CancellationToken cancellationToken)
    {
        string served;
        try
        {
            var network = serverConfiguration.GetNetworkConfiguration();
            using var http = httpClientFactory.CreateClient(NamedClient.Default);
            http.Timeout = TimeSpan.FromSeconds(5);
            var page = await http.GetStringAsync(
                new Uri($"http://127.0.0.1:{network.InternalHttpPort}{network.BaseUrl}/web/index.html"),
                cancellationToken).ConfigureAwait(false);
            served = page.Contains("XRay/client.js", StringComparison.Ordinal)
                ? "the script is in the page Jellyfin serves"
                : "the script is NOT in the page Jellyfin serves";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            served = $"could not read the page Jellyfin serves ({(ex is HttpRequestException { StatusCode: { } code } ? (int)code : ex.GetType().Name)})";
        }

        return $"{OverlayInjector.Registration}; {served}";
    }

    private static string Gpus()
    {
        var nodes = RenderNodes.All();
        if (nodes.Count == 0)
        {
            return "none found";
        }

        return string.Join(", ", nodes.Select(node =>
        {
            var name = Path.GetFileName(node);
            var vendor = Try(() => File.ReadAllText(Path.Combine("/sys/class/drm", name, "device", "vendor")).Trim());
            return $"{name} ({vendor switch { "0x8086" => "Intel", "0x10de" => "NVIDIA", "0x1002" => "AMD", _ => vendor }})";
        }));
    }

    private static string CastLimit(string pluginConfigurations)
    {
        var file = Path.Combine(pluginConfigurations, "Jellyfin.Plugin.Tmdb.xml");
        return File.Exists(file) ? XDocument.Load(file).Root?.Element("MaxCastMembers")?.Value ?? "default" : "TMDb plugin not set up";
    }

    private async Task<string> TitlesAsync(CancellationToken cancellationToken)
    {
        var titles = await overview.GetAsync(cancellationToken).ConfigureAwait(false);
        var counts = titles.GroupBy(t => t.State).ToDictionary(g => g.Key, g => g.Count());
        var waiting = titles.Count(t => t.State == TitleState.Waiting && t.Mode == TitleMode.Full);
        return $"{titles.Count} in all: {counts.GetValueOrDefault(TitleState.Analysed)} analysed, {counts.GetValueOrDefault(TitleState.Preview)} with a rough result only, "
            + $"{waiting} waiting, {titles.Count(t => t.Mode == TitleMode.Skip)} skipped and {titles.Count(t => t.Mode == TitleMode.VoiceOnly)} voice only by rules; "
            + $"{titles.Count(t => t.ReadOnlyMedia)} on read-only media";
    }

    private string Run()
    {
        var now = status.Current;
        var outcomes = string.Join(", ", now.Results.GroupBy(r => r.Outcome).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}"));
        var average = now.Results.Where(r => r.Outcome == TitleOutcome.Finished).Select(r => r.Seconds).DefaultIfEmpty().Average();
        return $"{now.Stage}{(now.Stage == AnalysisStage.Idle ? string.Empty : $", on the {(now.UsesGpu ? "GPU" : "CPU")}")}; "
            + $"this pass {now.Finished} of {now.Total} done, {now.Skipped} skipped, {now.Failed} failed; "
            + $"latest results since Jellyfin started: {(outcomes.Length == 0 ? "none" : outcomes)}"
            + (average switch { <= 0 => string.Empty, < 120 => $", {average:F0} s a title on average", _ => $", {average / 60:F0} min a title on average" });
    }

    // Jellyfin keeps the current log open for writing, so it is read without locking it.
    private static IEnumerable<string> LogLines(string folder)
    {
        foreach (var file in new DirectoryInfo(folder).GetFiles("log_*.log").OrderBy(f => f.LastWriteTimeUtc).TakeLast(LogFiles))
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                yield return line;
            }
        }
    }

    private static string Try(Func<string> read) => Try(read, out var error) ?? error!;

    private static T? Try<T>(Func<T> read, out string? error)
        where T : class
    {
        try
        {
            error = null;
            return read();
        }
        catch (Exception ex)
        {
            error = LogScrubber.Scrub($"{ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static async Task<string> TryAsync(Func<Task<string>> read)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return LogScrubber.Scrub($"failed: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
