using System.Globalization;
using Jellyfin.Plugin.XRay.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using XRay.Core;
using XRay.Core.Faces;
using XRay.Core.Media;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>Analyses every title in the chosen libraries that has no up-to-date result.</summary>
public class AnalysisTask(
    AnalysisQueue queue,
    CastFinder castFinder,
    ResultStore store,
    PlaybackThrottle throttle,
    AnalysisStatus status,
    IMediaEncoder encoder,
    IServerConfigurationManager serverConfiguration,
    IHttpClientFactory httpClientFactory,
    ILogger<AnalysisTask> logger) : IScheduledTask
{
    public string Name => "Analyse titles for X-Ray";

    public string Key => "XRayAnalysis";

    public string Description => "Works out who is on screen, and when, in the libraries chosen in the X-Ray settings.";

    public string Category => "X-Ray";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
        [new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(2).Ticks }];

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        // Jellyfin shows no progress at all until the first report.
        progress.Report(0);
        status.BeginRun();
        try
        {
            await RunAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            status.EndRun();
        }
    }

    private static string Describe(BaseItem item)
        => item is Episode episode
            ? string.Create(CultureInfo.InvariantCulture, $"{episode.SeriesName} S{episode.ParentIndexNumber:00}E{episode.IndexNumber:00}")
            : item.Name;

    private async Task RunAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var settings = Plugin.Settings;
        var titles = new List<BaseItem>();
        foreach (var item in queue.Titles(settings.LibraryIds))
        {
            if (await store.LoadAsync(item, cancellationToken).ConfigureAwait(false) is null)
            {
                titles.Add(item);
            }
        }

        logger.LogInformation("{Count} titles to analyse", titles.Count);
        if (titles.Count == 0)
        {
            return;
        }

        status.SetTitles(titles.Select(Describe).ToList());
        var renderNode = settings.UseGpu ? FindRenderNode() : null;
        using var analyzer = await CreateAnalyzerAsync(settings, renderNode, cancellationToken).ConfigureAwait(false);
        var ffmpeg = new FfmpegOptions { FfmpegPath = encoder.EncoderPath, FfprobePath = encoder.ProbePath, VaapiDevice = renderNode };
        var pipeline = new XRayPipeline(analyzer, ffmpeg, logger, throttle);
        for (var i = 0; i < titles.Count; i++)
        {
            var done = i;
            status.BeginTitle(i, analyzer.UsesGpu);
            var outcome = await AnalyzeAsync(
                pipeline,
                titles[i],
                new Progress<double>(value =>
                {
                    status.ReportTitle(value);
                    progress.Report(100 * (done + value) / titles.Count);
                }),
                cancellationToken).ConfigureAwait(false);
            status.EndTitle(outcome);
        }

        progress.Report(100);
    }

    private async Task<TitleOutcome> AnalyzeAsync(XRayPipeline pipeline, BaseItem item, IProgress<double> progress, CancellationToken cancellationToken)
    {
        try
        {
            var cast = await castFinder.FindAsync(item).ConfigureAwait(false);
            if (cast.All(member => member.Portraits.Count == 0))
            {
                logger.LogInformation("Skipping {Name}: its cast has no portraits yet", item.Name);
                return TitleOutcome.Skipped;
            }

            var document = await pipeline.AnalyzeAsync(new AnalysisRequest(item.Path, cast, []), progress, cancellationToken).ConfigureAwait(false);
            await store.SaveAsync(item, document, cancellationToken).ConfigureAwait(false);
            return TitleOutcome.Finished;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One bad file must not stop the rest of the library.
            logger.LogError(ex, "Could not analyse {Path}", item.Path);
            return TitleOutcome.Failed;
        }
    }

    private async Task<IFaceAnalyzer> CreateAnalyzerAsync(PluginConfiguration settings, string? renderNode, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(serverConfiguration.ApplicationPaths.DataPath, "xray", "models");
        var http = httpClientFactory.CreateClient(NamedClient.Default);
        http.Timeout = Timeout.InfiniteTimeSpan;
        var downloads = new DownloadReporter(status);
        var models = await new ModelStore(folder, http, logger, downloads).EnsureAsync(cancellationToken).ConfigureAwait(false);
        if (!settings.UseGpu || renderNode is null || !OpenVinoStore.IsSupported)
        {
            return new OnnxFaceAnalyzer(models);
        }

        try
        {
            var library = await new OpenVinoStore(folder, http, logger, downloads).EnsureAsync(cancellationToken).ConfigureAwait(false);
            var program = Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location)!, "xray-gpu");
            return await GpuFaceAnalyzer.StartAsync(program, models, library, () => new OnnxFaceAnalyzer(models), logger, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            logger.LogWarning(ex, "Intel GPU support could not be installed, recognising faces on the CPU");
            return new OnnxFaceAnalyzer(models);
        }
    }

    /// <summary>The GPU chosen in Jellyfin's playback settings, or the first one present.</summary>
    private string? FindRenderNode()
    {
        const string Devices = "/dev/dri";
        if (!Directory.Exists(Devices))
        {
            return null;
        }

        var encoding = serverConfiguration.GetEncodingOptions();
        return new[] { encoding.VaapiDevice, encoding.QsvDevice }
            .Concat(Directory.GetFiles(Devices, "renderD*").Order())
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Unlike <see cref="Progress{T}"/>, reports in order.</summary>
    private sealed class DownloadReporter(AnalysisStatus status) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => status.ReportDownload(value);
    }
}
