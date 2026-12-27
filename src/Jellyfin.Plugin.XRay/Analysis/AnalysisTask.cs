using Jellyfin.Plugin.XRay.Configuration;
using Jellyfin.Plugin.XRay.Corrections;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using XRay.Core;
using XRay.Core.Faces;
using XRay.Core.Media;
using XRay.Core.Models;
using XRay.Core.Selection;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>Analyses every title in the chosen libraries that has no up-to-date result.</summary>
public class AnalysisTask(
    AnalysisQueue queue,
    CastFinder castFinder,
    TmdbKey tmdbKey,
    TrickplayFinder trickplayFinder,
    SkipFinder skipFinder,
    ResultStore store,
    CorrectionService corrections,
    ILibraryManager libraryManager,
    PlaybackThrottle throttle,
    AnalysisStatus status,
    IMediaEncoder encoder,
    IServerConfigurationManager serverConfiguration,
    IHttpClientFactory httpClientFactory,
    ILogger<AnalysisTask> logger) : IScheduledTask
{
    // Time a quick result takes compared with a full one, for the progress bar.
    private const double PreviewCost = 0.15;
    private const double RenameCost = 0.05;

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

    private async Task RunAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var settings = Plugin.Settings;
        var titles = new List<Video>();
        var grown = new List<Video>();
        var previews = new List<(Video Item, ThumbnailSheets Thumbnails)>();
        var rules = settings.Rules();
        var leftOut = new Dictionary<string, int>();
        foreach (var item in queue.Titles(settings.LibraryIds))
        {
            // Voice only means nothing yet: voice matching isn't built.
            if (queue.Decide(item, rules) is { Mode: not TitleMode.Full } decision)
            {
                leftOut[decision.Rule!] = leftOut.GetValueOrDefault(decision.Rule!) + 1;
                continue;
            }

            var result = await store.SummarizeAsync(item, cancellationToken).ConfigureAwait(false);
            if (result is { Preview: false })
            {
                if (castFinder.HasOthersThan(item, result.People.Select(p => p.Name)))
                {
                    grown.Add(item);
                }

                continue;
            }

            titles.Add(item);
            if (result is null && await trickplayFinder.FindAsync(item).ConfigureAwait(false) is { } thumbnails)
            {
                previews.Add((item, thumbnails));
            }
        }

        store.DeleteProgressExcept(titles);
        logger.LogInformation("{Count} titles to analyse, {Previews} of them with trickplay images for a quick result first", titles.Count, previews.Count);
        foreach (var (rule, count) in leftOut)
        {
            logger.LogInformation("{Count} titles left out by the rule for {Rule}", count, rule);
        }

        var renames = await FindRenamesAsync(grown, cancellationToken).ConfigureAwait(false);
        if (titles.Count == 0 && renames.Count == 0)
        {
            return;
        }

        status.BeginLoading();
        var renderNode = settings.UseGpu ? FindRenderNode() : null;
        using var analyzer = await CreateAnalyzerAsync(settings, renderNode, cancellationToken).ConfigureAwait(false);
        var ffmpeg = new FfmpegOptions { FfmpegPath = encoder.EncoderPath, FfprobePath = encoder.ProbePath, VaapiDevice = renderNode };
        var portraits = CreatePortraits(settings);
        var pipeline = new XRayPipeline(analyzer, ffmpeg, logger, throttle);

        // Seconds each, and they improve titles that people may already be watching, so these go first.
        var work = (renames.Count * RenameCost) + (previews.Count * PreviewCost) + titles.Count;
        var renameShare = renames.Count * RenameCost / work;
        await RunPassAsync(
            AnalysisStage.UpdatingNames,
            renames,
            (i, _) => RenameAsync(renames[i], pipeline, portraits, cancellationToken),
            analyzer,
            value => progress.Report(100 * renameShare * value)).ConfigureAwait(false);

        // Everything gets a quick result before anything gets a full one, so X-Ray appears early.
        var previewShare = previews.Count * PreviewCost / work;
        await RunPassAsync(
            AnalysisStage.Previewing,
            previews.Select(p => p.Item).ToList(),
            (i, report) => AnalyzeAsync(
                previews[i].Item,
                request => pipeline.PreviewAsync(request, previews[i].Thumbnails, report, cancellationToken),
                null,
                cancellationToken),
            analyzer,
            value => progress.Report(100 * (renameShare + (previewShare * value)))).ConfigureAwait(false);
        await RunPassAsync(
            AnalysisStage.RecognisingFaces,
            titles,
            (i, report) => AnalyzeAsync(titles[i], request => pipeline.AnalyzeAsync(request, report, cancellationToken), portraits, cancellationToken),
            analyzer,
            value => progress.Report(100 * (1 - ((1 - value) * titles.Count / work)))).ConfigureAwait(false);
    }

    private async Task RunPassAsync(
        AnalysisStage stage,
        IReadOnlyList<Video> titles,
        Func<int, IProgress<double>, Task<TitleOutcome>> process,
        IFaceAnalyzer analyzer,
        Action<double> report)
    {
        if (titles.Count == 0)
        {
            return;
        }

        status.BeginPass(stage, titles.Select(t => (t.Id, libraryManager.Describe(t))).ToList());
        for (var i = 0; i < titles.Count; i++)
        {
            var index = i;
            status.BeginTitle(index, analyzer.UsesGpu);
            var outcome = await process(index, new InlineProgress(value =>
            {
                status.ReportTitle(value);
                report((index + value) / titles.Count);
            })).ConfigureAwait(false);
            status.EndTitle(outcome);
            report((index + 1.0) / titles.Count);
        }
    }

    private async Task<TitleOutcome> AnalyzeAsync(
        Video item,
        Func<AnalysisRequest, Task<XRayDocument>> analyze,
        TmdbPortraits? portraits,
        CancellationToken cancellationToken)
    {
        try
        {
            var cast = await castFinder.FindAsync(item).ConfigureAwait(false);
            if (cast.All(member => member.Portraits.Count == 0 && (portraits is null || member.TmdbId is null)))
            {
                logger.LogInformation("Skipping {Name}: its cast has no portraits yet", item.Name);
                return TitleOutcome.Skipped;
            }

            var skip = await skipFinder.FindAsync(item).ConfigureAwait(false);
            var document = await analyze(new AnalysisRequest(
                item.Path,
                cast,
                skip,
                store.ProgressPath(item),
                portraits is null ? null : (member, token) => FindMoreAsync(portraits, member, token))).ConfigureAwait(false);
            if (document.Preview)
            {
                await store.SaveAsync(item, document, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await corrections.SaveNewAsync(item, document, cancellationToken).ConfigureAwait(false);
            }

            return TitleOutcome.Finished;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One bad file must not stop the rest of the library.
            logger.LogError(ex, "Could not analyse {Path}", item.Path);
            return TitleOutcome.Failed;
        }
    }

    /// <summary>Leaves out results from before faces were saved with them.</summary>
    private async Task<List<Video>> FindRenamesAsync(List<Video> grown, CancellationToken cancellationToken)
    {
        var renames = new List<Video>();
        foreach (var item in grown)
        {
            if (await store.LoadAsync(item, cancellationToken).ConfigureAwait(false) is { } document && XRayPipeline.CanRename(document))
            {
                renames.Add(item);
            }
        }

        if (grown.Count > 0)
        {
            logger.LogInformation(
                "The cast of {Count} analysed titles has grown. {Old} of them were analysed by version 0.1.7 or older and only get new names if their .xray.json file is deleted",
                grown.Count,
                grown.Count - renames.Count);
        }

        return renames;
    }

    private async Task<TitleOutcome> RenameAsync(Video item, XRayPipeline pipeline, TmdbPortraits? portraits, CancellationToken cancellationToken)
    {
        try
        {
            if (await store.LoadAsync(item, cancellationToken).ConfigureAwait(false) is { } document)
            {
                var request = new AnalysisRequest(
                    item.Path,
                    await castFinder.FindAsync(item).ConfigureAwait(false),
                    [],
                    MorePortraits: portraits is null ? null : (member, token) => FindMoreAsync(portraits, member, token));
                if (await pipeline.RenameAsync(document, request, cancellationToken).ConfigureAwait(false) is { } renamed)
                {
                    await corrections.SaveRenamedAsync(item, CorrectionService.VersionOf(document), renamed, cancellationToken).ConfigureAwait(false);
                }
            }

            return TitleOutcome.Finished;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not update the names of {Path}", item.Path);
            return TitleOutcome.Failed;
        }
    }

    private static async Task<IReadOnlyList<string>> FindMoreAsync(TmdbPortraits portraits, CastMember member, CancellationToken cancellationToken)
        => member.TmdbId is { } id ? await portraits.FindAsync(id, cancellationToken).ConfigureAwait(false) : [];

    /// <summary>Returns null if the admin has given no TMDB key.</summary>
    private TmdbPortraits? CreatePortraits(PluginConfiguration settings)
        => tmdbKey.Find(settings) is { } key
            ? new TmdbPortraits(
                Path.Combine(serverConfiguration.ApplicationPaths.DataPath, "xray", "portraits"),
                httpClientFactory.CreateClient(NamedClient.Default),
                key,
                logger)
            : null;

    private async Task<IFaceAnalyzer> CreateAnalyzerAsync(PluginConfiguration settings, string? renderNode, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(serverConfiguration.ApplicationPaths.DataPath, "xray", "models");
        var http = httpClientFactory.CreateClient(NamedClient.Default);
        http.Timeout = Timeout.InfiniteTimeSpan;
        var downloads = new DownloadReporter(status);
        var models = await new ModelStore(folder, http, logger, downloads).EnsureAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Only Linux on x64 carries its library; other systems download theirs once.
            await new OnnxRuntimeStore(folder, http, logger, downloads).EnsureAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "The face recognition library for this system could not be downloaded. X-Ray tries again at the next run");
            throw;
        }

        // CoreML is part of ONNX Runtime's Mac library, which already links it and Metal into this process, and the
        // allocator clash that keeps Linux drivers out of Jellyfin doesn't exist on a Mac. So it runs here, not in
        // xray-gpu. Measured on an M1 Pro: 1.8 times as fast as the CPU, with the same names.
        if (settings.UseGpu && CoreMLSupport.IsSupported)
        {
            return OnnxFaceAnalyzer.TryCreateOnCoreML(models, Path.Combine(folder, "coreml"), logger)
                ?? new OnnxFaceAnalyzer(models);
        }

        if (!settings.UseGpu || !OpenVinoStore.IsSupported)
        {
            return new OnnxFaceAnalyzer(models);
        }

        var program = Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location)!, "xray-gpu");

        // NVIDIA first: such a card is far faster than any Intel GPU likely beside it. It needs no render node, which
        // Docker often doesn't pass for NVIDIA.
        if (NvidiaGpus.Find() is { } nvidia)
        {
            if (nvidia.Problem is not null)
            {
                logger.LogWarning("Not recognising faces on the NVIDIA card: {Problem}", nvidia.Problem);
            }
            else
            {
                try
                {
                    var libraries = await new CudaStore(folder, http, logger, downloads).EnsureAsync(cancellationToken).ConfigureAwait(false);
                    var environment = new Dictionary<string, string>
                    {
                        ["LD_LIBRARY_PATH"] = libraries + (Environment.GetEnvironmentVariable("LD_LIBRARY_PATH") is { Length: > 0 } path ? ":" + path : string.Empty)
                    };
                    var onNvidia = await GpuFaceAnalyzer.StartAsync(program, models, libraries, () => new OnnxFaceAnalyzer(models), logger, cancellationToken, environment).ConfigureAwait(false);
                    if (onNvidia.UsesGpu)
                    {
                        return onNvidia;
                    }

                    // It said why. An Intel GPU beside it is still better than the CPU.
                    onNvidia.Dispose();
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    logger.LogWarning(ex, "NVIDIA GPU support could not be installed");
                }
            }
        }

        if (renderNode is null || !RenderNodes.AnyMayBeIntel())
        {
            logger.LogInformation("Recognising faces on the CPU: this needs an Intel or NVIDIA GPU, and none is usable");
            return new OnnxFaceAnalyzer(models);
        }

        try
        {
            var library = await new OpenVinoStore(folder, http, logger, downloads).EnsureAsync(cancellationToken).ConfigureAwait(false);
            return await GpuFaceAnalyzer.StartAsync(program, models, library, () => new OnnxFaceAnalyzer(models), logger, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Intel GPU support could not be installed, recognising faces on the CPU");
            return new OnnxFaceAnalyzer(models);
        }
    }

    /// <summary>The GPU chosen in Jellyfin's playback settings, or the first one present.</summary>
    private string? FindRenderNode()
    {
        var present = RenderNodes.All();
        if (present.Count == 0)
        {
            return null;
        }

        // NVIDIA's nodes cannot decode through VAAPI, so only a device the admin chose is tried on them.
        var encoding = serverConfiguration.GetEncodingOptions();
        return new[] { encoding.VaapiDevice, encoding.QsvDevice }
            .Concat(present.Where(node => !RenderNodes.IsNvidia(node)))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Unlike <see cref="Progress{T}"/>, reports in order.</summary>
    private sealed class DownloadReporter(AnalysisStatus status) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => status.ReportDownload(value);
    }

    /// <summary>Unlike <see cref="Progress{T}"/>, reports on the calling thread and so in order.</summary>
    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
