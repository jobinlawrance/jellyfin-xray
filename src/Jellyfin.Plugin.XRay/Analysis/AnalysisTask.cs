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
using XRay.Core.Voice;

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
    private const double ListenCost = 0.1;
    private const double ImproveCost = 0.05;
    private const double RedetectCost = 0.7;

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
        var listens = new List<Video>();
        var previews = new List<(Video Item, ThumbnailSheets Thumbnails)>();
        var analysed = new List<Video>();
        var improves = new List<(Video Item, TitleUpdate Update)>();
        var reanalyses = new List<(Video Item, DateTimeOffset GeneratedAt)>();
        var rules = settings.Rules();
        var leftOut = new Dictionary<string, int>();
        foreach (var item in queue.Titles(settings.LibraryIds))
        {
            // Voice only means nothing yet: voices are learned from faces, so a title without faces has none to learn.
            if (queue.Decide(item, rules) is { Mode: not TitleMode.Full } decision)
            {
                leftOut[decision.Rule!] = leftOut.GetValueOrDefault(decision.Rule!) + 1;
                continue;
            }

            var result = await store.SummarizeAsync(item, cancellationToken).ConfigureAwait(false);
            if (result is { Preview: false })
            {
                analysed.Add(item);

                // Every improvement since the title was analysed, applied in one pass.
                var update = ImprovementPlanner.Plan(
                    Improvements.All,
                    result.Level,
                    result.Voices?.Level,
                    result.CanRename,
                    store.HasKeptData(item),
                    store.HasKeptFrames(item),
                    settings.ApprovedLevel,
                    settings.UseVoices);
                if (update.Faces == FaceUpdate.Reanalyse)
                {
                    reanalyses.Add((item, result.GeneratedAt));
                }
                else if (update.IsAutomatic)
                {
                    improves.Add((item, update));
                }

                if (castFinder.HasOthersThan(item, result.People.Select(p => p.Name)))
                {
                    grown.Add(item);
                }
                else if (settings.UseVoices && result.Voices is null && !update.IsAutomatic)
                {
                    listens.Add(item);
                }

                continue;
            }

            titles.Add(item);
            if (result is null && await trickplayFinder.FindAsync(item).ConfigureAwait(false) is { } thumbnails)
            {
                previews.Add((item, thumbnails));
            }
        }

        // Agreed by the admin: after titles never analysed. Data kept from the earlier analysis must not be reused.
        foreach (var (item, generatedAt) in reanalyses)
        {
            store.DeleteDataOlderThan(item, generatedAt);
            titles.Add(item);
        }

        store.DeleteProgressExcept(titles.Concat(listens).Concat(grown).Concat(improves.Select(i => i.Item)), analysed, settings.KeepAnalysisData, settings.KeepFrames);
        logger.LogInformation("{Count} titles to analyse, {Previews} of them with trickplay images for a quick result first", titles.Count, previews.Count);
        if (improves.Count > 0 || reanalyses.Count > 0)
        {
            logger.LogInformation(
                "{Improves} analysed titles get this version's improvements without reading the video, {Reanalyses} by analysing them again",
                improves.Count,
                reanalyses.Count);
        }
        foreach (var (rule, count) in leftOut)
        {
            logger.LogInformation("{Count} titles left out by the rule for {Rule}", count, rule);
        }

        var renames = await FindRenamesAsync(grown, cancellationToken).ConfigureAwait(false);

        // New names mean new voices.
        if (settings.UseVoices)
        {
            listens.AddRange(renames);
        }

        if (titles.Count == 0 && renames.Count == 0 && listens.Count == 0 && improves.Count == 0)
        {
            return;
        }

        status.BeginLoading();
        var renderNode = settings.UseGpu ? FindRenderNode() : null;
        using var analyzer = await CreateAnalyzerAsync(settings, renderNode, cancellationToken).ConfigureAwait(false);
        var ffmpeg = new FfmpegOptions { FfmpegPath = encoder.EncoderPath, FfprobePath = encoder.ProbePath, VaapiDevice = renderNode };
        var portraits = CreatePortraits(settings);
        using var voices = settings.UseVoices ? await CreateVoicesAsync(cancellationToken).ConfigureAwait(false) : null;
        var pipeline = new XRayPipeline(analyzer, ffmpeg, logger, throttle) { Voices = voices };

        // Seconds each, and they improve titles that people may already be watching, so these go first.
        // Looking at kept frames again costs about what recognising faces in them did the first time, without decoding.
        var improveWork = improves.Sum(i => i.Update.Faces == FaceUpdate.Redetect ? RedetectCost : ImproveCost);
        var work = (renames.Count * RenameCost) + improveWork + (previews.Count * PreviewCost) + titles.Count
            + (voices is null ? 0 : (listens.Count + improves.Count) * ListenCost);
        var renameShare = renames.Count * RenameCost / work;
        await RunPassAsync(
            AnalysisStage.UpdatingNames,
            renames,
            (i, _) => RenameAsync(renames[i], pipeline, portraits, cancellationToken),
            analyzer,
            value => progress.Report(100 * renameShare * value)).ConfigureAwait(false);

        var improveShare = (improveWork + (voices is null ? 0 : improves.Count * ListenCost)) / work;
        await RunPassAsync(
            AnalysisStage.Improving,
            improves.Select(i => i.Item).ToList(),
            (i, report) => ImproveAsync(improves[i].Item, improves[i].Update, pipeline, portraits, report, cancellationToken),
            analyzer,
            value => progress.Report(100 * (renameShare + (improveShare * value)))).ConfigureAwait(false);
        renameShare += improveShare;

        // Everything gets a quick result before anything gets a full one, so X-Ray appears early.
        var previewShare = previews.Count * PreviewCost / work;
        await RunPassAsync(
            AnalysisStage.Previewing,
            previews.Select(p => p.Item).ToList(),
            (i, report) => AnalyzeAsync(
                previews[i].Item,
                request => pipeline.PreviewAsync(request, previews[i].Thumbnails, report, cancellationToken),
                null,
                null,
                cancellationToken),
            analyzer,
            value => progress.Report(100 * (renameShare + (previewShare * value)))).ConfigureAwait(false);
        var faceShare = titles.Count / work;
        await RunPassAsync(
            AnalysisStage.RecognisingFaces,
            titles,
            (i, report) => AnalyzeAsync(titles[i], request => pipeline.AnalyzeAsync(request, report, cancellationToken), portraits, voices is null ? null : pipeline, cancellationToken),
            analyzer,
            value => progress.Report(100 * (renameShare + previewShare + (faceShare * value)))).ConfigureAwait(false);

        // Titles whose faces were done before voices were turned on, or before their names changed.
        if (voices is not null)
        {
            await RunPassAsync(
                AnalysisStage.ListeningForVoices,
                listens,
                (i, _) => ListenAsync(listens[i], pipeline, cancellationToken),
                analyzer,
                value => progress.Report(100 * (1 - ((1 - value) * listens.Count * ListenCost / work)))).ConfigureAwait(false);
        }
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
        XRayPipeline? listener,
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
            var request = new AnalysisRequest(
                item.Path,
                cast,
                skip,
                store.ProgressPath(item),
                portraits is null ? null : (member, token) => FindMoreAsync(portraits, member, token),
                listener is null ? null : await AudioOfAsync(item, cancellationToken).ConfigureAwait(false),
                Plugin.Settings.KeepFrames);
            var document = await analyze(request).ConfigureAwait(false);
            if (document.Preview)
            {
                await store.SaveAsync(item, document, cancellationToken).ConfigureAwait(false);
                return TitleOutcome.Finished;
            }

            await corrections.SaveNewAsync(item, document, cancellationToken).ConfigureAwait(false);

            // Voices are learned from the faces with kept fixes applied, so from the saved result.
            if (listener is not null && await store.LoadAsync(item, cancellationToken).ConfigureAwait(false) is { Preview: false } saved)
            {
                await SaveVoicesAsync(item, saved, await listener.AddVoicesAsync(saved, request, cancellationToken).ConfigureAwait(false), cancellationToken)
                    .ConfigureAwait(false);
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

    /// <summary>Brings a newer version's improvements to an analysed title without reading its video.</summary>
    private async Task<TitleOutcome> ImproveAsync(
        Video item,
        TitleUpdate update,
        XRayPipeline pipeline,
        TmdbPortraits? portraits,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        try
        {
            if (await store.LoadAsync(item, cancellationToken).ConfigureAwait(false) is not { Preview: false } document)
            {
                return TitleOutcome.Skipped;
            }

            var listen = pipeline.Voices is not null;
            var request = new AnalysisRequest(
                item.Path,
                await castFinder.FindAsync(item).ConfigureAwait(false),
                await skipFinder.FindAsync(item).ConfigureAwait(false),
                store.ProgressPath(item),
                portraits is null ? null : (member, token) => FindMoreAsync(portraits, member, token),
                listen ? await AudioOfAsync(item, cancellationToken).ConfigureAwait(false) : null);
            if (update.Faces == FaceUpdate.Rename && XRayPipeline.CanRename(document))
            {
                var renamed = await pipeline.RenameAsync(document, request, cancellationToken).ConfigureAwait(false) ?? document;
                if (!await corrections.SaveRenamedAsync(item, CorrectionService.VersionOf(document), renamed with { Level = Improvements.Current }, cancellationToken)
                    .ConfigureAwait(false))
                {
                    return TitleOutcome.Skipped;
                }
            }
            else if (update.Faces == FaceUpdate.Redetect)
            {
                if (await pipeline.RedetectAsync(document, request, progress, cancellationToken).ConfigureAwait(false) is not { } improved)
                {
                    // Dropped, so the next plan doesn't try them again but waits for the video to be read.
                    logger.LogInformation("{Name}: its kept frames can't be used, so it waits to be analysed again", item.Name);
                    store.DeleteKeptFrames(item);
                    return TitleOutcome.Skipped;
                }

                await corrections.SaveNewAsync(item, improved, cancellationToken).ConfigureAwait(false);
            }
            else if (update.Faces is FaceUpdate.Rename or FaceUpdate.Reconclude)
            {
                if (await pipeline.ReconcludeAsync(document, request, cancellationToken).ConfigureAwait(false) is not { } improved)
                {
                    // Gone since the run began, from another file or not covering the title: dropped, so the next plan
                    // doesn't try it again but looks at kept frames, or waits for the video to be read.
                    logger.LogInformation("{Name}: its kept analysis data can't be used, so it waits to be analysed again", item.Name);
                    store.DeleteKeptData(item);
                    return TitleOutcome.Skipped;
                }

                await corrections.SaveNewAsync(item, improved, cancellationToken).ConfigureAwait(false);
            }

            // Voices are learned from the saved faces, with kept fixes applied.
            if (listen && (update.Relisten || update.Faces != FaceUpdate.None || document.Voices is null)
                && await store.LoadAsync(item, cancellationToken).ConfigureAwait(false) is { Preview: false } saved)
            {
                var heard = await pipeline.AddVoicesAsync(saved with { Voices = null }, request, cancellationToken).ConfigureAwait(false);
                if (!await SaveVoicesAsync(item, saved, heard, cancellationToken).ConfigureAwait(false) && !FacesChanged(update))
                {
                    // Only voices were to change, and they didn't: it is tried again at the next run.
                    return TitleOutcome.Failed;
                }
            }
            else if (update.Relisten && !listen && !FacesChanged(update))
            {
                // Voices were to be learned again, but the voice models couldn't be had.
                return TitleOutcome.Failed;
            }

            return TitleOutcome.Finished;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not improve {Path}", item.Path);
            return TitleOutcome.Failed;
        }
    }

    /// <summary>Adds voices to a title whose faces are already done.</summary>
    private async Task<TitleOutcome> ListenAsync(Video item, XRayPipeline pipeline, CancellationToken cancellationToken)
    {
        try
        {
            if (await store.LoadAsync(item, cancellationToken).ConfigureAwait(false) is not { Preview: false, Voices: null } document)
            {
                return TitleOutcome.Skipped;
            }

            var request = new AnalysisRequest(
                item.Path,
                [],
                await skipFinder.FindAsync(item).ConfigureAwait(false),
                store.ProgressPath(item),
                Audio: await AudioOfAsync(item, cancellationToken).ConfigureAwait(false));
            var heard = await pipeline.AddVoicesAsync(document, request, cancellationToken).ConfigureAwait(false);
            return await SaveVoicesAsync(item, document, heard, cancellationToken).ConfigureAwait(false) ? TitleOutcome.Finished : TitleOutcome.Failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not listen for voices in {Path}", item.Path);
            return TitleOutcome.Failed;
        }
    }

    private static bool FacesChanged(TitleUpdate update) => update.Faces is not (FaceUpdate.None or FaceUpdate.AwaitingApproval);

    private async Task<bool> SaveVoicesAsync(Video item, XRayDocument learnedFrom, XRayDocument heard, CancellationToken cancellationToken)
    {
        if (heard.Voices is not { } voices)
        {
            return false;
        }

        if (!await corrections.SaveVoicesAsync(item, learnedFrom, voices, cancellationToken).ConfigureAwait(false))
        {
            logger.LogInformation("{Name} changed while listening for voices; they are learned again at the next run", item.Name);
            return false;
        }

        return true;
    }

    /// <summary>The audio track in the title's original language when Jellyfin knows it, else the file's choice.</summary>
    private async Task<AudioTrack?> AudioOfAsync(Video item, CancellationToken cancellationToken)
    {
        var ffmpeg = new FfmpegOptions { FfmpegPath = encoder.EncoderPath, FfprobePath = encoder.ProbePath };
#if NET10_0_OR_GREATER
        var language = libraryManager.MainVersionOf(item).GetInheritedOriginalLanguage();
#else
        string? language = null;
#endif
        try
        {
            var tracks = await AudioReader.ListTracksAsync(ffmpeg, item.Path, cancellationToken).ConfigureAwait(false);
            return AudioReader.Choose(tracks, string.IsNullOrEmpty(language) ? null : language);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            logger.LogWarning("Could not list the audio tracks of {Path}: {Error}", item.Path, ex.Message);
            return null;
        }
    }

    /// <summary>Returns null, leaving voices out of this run, if their models cannot be had.</summary>
    private async Task<VoiceAnalyzer?> CreateVoicesAsync(CancellationToken cancellationToken)
    {
        var folder = Path.Combine(serverConfiguration.ApplicationPaths.DataPath, "xray", "models", "voice");
        var http = httpClientFactory.CreateClient(NamedClient.Default);
        http.Timeout = Timeout.InfiniteTimeSpan;
        try
        {
            var models = await new VoiceModelStore(folder, http, logger, new DownloadReporter(status)).EnsureAsync(cancellationToken).ConfigureAwait(false);
            return new VoiceAnalyzer(models);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            logger.LogError(ex, "The voice models could not be loaded, so voices are left out of this run");
            return null;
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
