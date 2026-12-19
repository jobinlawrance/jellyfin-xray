using System.Diagnostics;
using Microsoft.Extensions.Logging;
using XRay.Core.Clustering;
using XRay.Core.Faces;
using XRay.Core.Imaging;
using XRay.Core.Labelling;
using XRay.Core.Media;
using XRay.Core.Models;

namespace XRay.Core;

/// <summary>A cast member with paths to their portrait images.</summary>
public sealed record CastMember(string Name, string? Role, string? TmdbId, string? JellyfinId, IReadOnlyList<string> Portraits);

/// <param name="MediaPath">The video file.</param>
/// <param name="Cast">This title's cast in billing order, including an episode's guest stars.</param>
/// <param name="Skip">Ranges to ignore, such as intros and recaps.</param>
/// <param name="ProgressPath">
/// Where to note what has been seen so far, so a stopped analysis carries on from there, or null to always start
/// afresh. The caller deletes it once the result is saved.
/// </param>
public sealed record AnalysisRequest(
    string MediaPath,
    IReadOnlyList<CastMember> Cast,
    IReadOnlyList<TimeRange> Skip,
    string? ProgressPath = null);

/// <summary>Lets the host slow the pipeline down while the server is busy.</summary>
public interface IWorkThrottle
{
    /// <summary>Called after each frame with the time it took; returns when the next may start.</summary>
    Task PauseAsync(TimeSpan lastWork, CancellationToken cancellationToken);
}

/// <summary>Works out who is on screen, and when, for one title.</summary>
public sealed class XRayPipeline(IFaceAnalyzer analyzer, FfmpegOptions ffmpeg, ILogger logger, IWorkThrottle? throttle = null)
{
    private const int MaxThumbnails = 10;

    // Pictures of a person are taken at least this many seconds apart, so they differ.
    private const double ThumbnailSpacing = 10;

    // How far either side of a frame its faces are assumed to stay, in seconds.
    private const double MaxReach = 5;

    /// <summary>Width frames are scaled to. Wider keeps smaller faces but costs memory.</summary>
    public int FrameWidth { get; init; } = 1280;

    /// <summary>Faces whose raw vector is shorter than this are too unclear to identify anyone.</summary>
    public float MinFaceQuality { get; init; } = 10;

    /// <summary>Watches the video, looking at a frame every few seconds.</summary>
    public async Task<XRayDocument> AnalyzeAsync(
        AnalysisRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var media = MediaFingerprint.Of(request.MediaPath);
        var references = await EmbedCastAsync(request.Cast, cancellationToken).ConfigureAwait(false);
        var video = await VideoInfo.ProbeAsync(ffmpeg, request.MediaPath, cancellationToken).ConfigureAwait(false);
        var (width, height) = video.FitWidth(FrameWidth);

        using var log = WatchLog.Open(request.ProgressPath, media);
        if (log.Frames.Count > 0)
        {
            logger.LogInformation("{Path}: carrying on from {Time:F0} s", request.MediaPath, log.Frames[^1].Time);
        }

        try
        {
            await WatchAsync(ffmpeg, request, log, video.Duration, width, height, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException ex) when (ffmpeg.VaapiDevice is not null)
        {
            // Not every GPU decodes every codec, and rotated video needs a software filter.
            logger.LogWarning("{Path}: GPU decoding failed, carrying on with the CPU. {Error}", request.MediaPath, ex.Message);
            await WatchAsync(ffmpeg with { VaapiDevice = null }, request, log, video.Duration, width, height, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        logger.LogInformation(
            "{Path}: {Frames} frames watched in {Seconds:F1} s",
            request.MediaPath,
            log.Frames.Count,
            Stopwatch.GetElapsedTime(started).TotalSeconds);
        progress?.Report(1);
        return Conclude(request, media, video.Duration, log.Frames, references, width, height);
    }

    /// <summary>Makes a rough result from small pictures that already exist, without reading the video.</summary>
    public async Task<XRayDocument> PreviewAsync(
        AnalysisRequest request,
        ThumbnailSheets thumbnails,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var media = MediaFingerprint.Of(request.MediaPath);
        var references = await EmbedCastAsync(request.Cast, cancellationToken).ConfigureAwait(false);
        var video = await VideoInfo.ProbeAsync(ffmpeg, request.MediaPath, cancellationToken).ConfigureAwait(false);
        using var log = WatchLog.Open(null, media);
        var (width, height) = (0, 0);
        foreach (var frame in thumbnails.Read().TakeWhile(frame => frame.Time < video.Duration))
        {
            (width, height) = (frame.Width, frame.Height);
            await LookAsync(frame, request.Skip, log, cancellationToken).ConfigureAwait(false);
            progress?.Report(Math.Min(1, frame.Time / video.Duration));
        }

        progress?.Report(1);
        return Conclude(request, media, video.Duration, log.Frames, references, width, height) with { Preview = true };
    }

    /// <summary>Gives each frame the stretch of the title nearest to it.</summary>
    internal static IReadOnlyList<TimeRange> Spans(IReadOnlyList<double> times, double duration)
        => times
            .Select((time, i) => new TimeRange(
                i == 0 ? 0 : (times[i - 1] + time) / 2,
                i == times.Count - 1 ? Math.Max(time, duration) : (time + times[i + 1]) / 2))
            .ToList();

    private static XRayCluster Describe(int id, FaceCluster cluster, ClusterLabel? label, int width, int height)
    {
        var thumbnails = cluster.Sightings
            .OrderByDescending(s => s.Face.Quality)
            .DistinctBy(s => (int)(s.Point.Time / ThumbnailSpacing))
            .Take(MaxThumbnails)
            .Select(s => new XRayThumbnail(
                Math.Round(s.Point.Time, 3),
                Math.Round(s.Face.Box.Left / width, 4),
                Math.Round(s.Face.Box.Top / height, 4),
                Math.Round(s.Face.Box.Width / width, 4),
                Math.Round(s.Face.Box.Height / height, 4)))
            .ToList();
        return new XRayCluster(
            id,
            label?.CastIndex,
            Math.Round(label?.Confidence ?? 0, 3),
            Math.Round(label?.Similarity ?? 0, 3),
            thumbnails,
            cluster.Appearances.Select(Rounded).ToList(),
            Signature: FaceSignature.Of(cluster.Embedding));
    }

    private static TimeRange Rounded(TimeRange range) => new(Math.Round(range.Start, 3), Math.Round(range.End, 3));

    /// <summary>Works out who is who, and where scenes change, from what was seen.</summary>
    private XRayDocument Conclude(
        AnalysisRequest request,
        MediaFingerprint media,
        double duration,
        IReadOnlyList<WatchedFrame> frames,
        IReadOnlyList<CastReference> references,
        int width,
        int height)
    {
        var spans = Spans(frames.Select(f => f.Time).ToList(), duration);
        var sightings = frames
            .SelectMany((frame, i) =>
            {
                var covers = new TimeRange(Math.Max(spans[i].Start, frame.Time - MaxReach), Math.Min(spans[i].End, frame.Time + MaxReach));
                return frame.Faces.Select(face => new FaceSighting(new SamplePoint(i, frame.Time, covers), face));
            })
            .ToList();
        var scenes = new SceneDetector().Detect(spans, frames.Select(f => f.Look).ToList());
        var clusters = new FaceClusterer().Cluster(sightings);
        var labels = new CastLabeller().Label(clusters, references);
        logger.LogInformation(
            "{Path}: {Scenes} scenes, {Faces} faces in {Clusters} clusters, {Named} of them named",
            request.MediaPath,
            scenes.Count,
            sightings.Count,
            clusters.Count,
            labels.Count(l => l is not null));
        return new XRayDocument
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Duration = duration,
            Media = media,
            People = request.Cast.Select((p, i) => new XRayPerson(i, p.Name, p.Role, p.TmdbId, p.JellyfinId)).ToList(),
            Scenes = scenes.Select(Rounded).ToList(),
            Clusters = clusters.Select((cluster, i) => Describe(i, cluster, labels[i], width, height)).ToList()
        };
    }

    /// <summary>Looks at the frames the log does not have yet.</summary>
    private async Task WatchAsync(
        FfmpegOptions decoder,
        AnalysisRequest request,
        WatchLog log,
        double duration,
        int width,
        int height,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var reader = new FrameReader(decoder);
        var choice = await reader.ChooseAsync(request.MediaPath, duration, cancellationToken).ConfigureAwait(false);
        var start = log.Frames.Count == 0 ? 0 : log.Frames[^1].Time + (choice == FrameChoice.Steady ? reader.Interval : 0.1);
        if (start >= duration)
        {
            return;
        }

        await foreach (var frame in reader.ReadAsync(request.MediaPath, choice, start, width, height, cancellationToken).ConfigureAwait(false))
        {
            // Seeking is not exact in every format.
            if (log.Frames.Count > 0 && frame.Time <= log.Frames[^1].Time)
            {
                continue;
            }

            await LookAsync(frame, request.Skip, log, cancellationToken).ConfigureAwait(false);
            progress?.Report(Math.Min(1, frame.Time / duration));
        }
    }

    private async Task LookAsync(RgbFrame frame, IReadOnlyList<TimeRange> skip, WatchLog log, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var faces = skip.Any(range => range.Contains(frame.Time))
            ? []
            : await analyzer.AnalyzeAsync(frame, cancellationToken).ConfigureAwait(false);
        log.Add(new WatchedFrame(frame.Time, FrameLook.Of(frame), faces.Where(f => f.Quality >= MinFaceQuality).ToList()));
        if (throttle is not null)
        {
            await throttle.PauseAsync(Stopwatch.GetElapsedTime(started), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<CastReference>> EmbedCastAsync(IReadOnlyList<CastMember> cast, CancellationToken cancellationToken)
    {
        var references = new List<CastReference>();
        for (var i = 0; i < cast.Count; i++)
        {
            var embeddings = new List<float[]>();
            foreach (var path in cast[i].Portraits)
            {
                if (ImageLoader.Load(path) is not { } image)
                {
                    logger.LogWarning("Could not read the portrait of {Name} at {Path}", cast[i].Name, path);
                    continue;
                }

                var faces = await analyzer.AnalyzeAsync(image, cancellationToken).ConfigureAwait(false);
                if (faces.MaxBy(f => f.Box.Width * f.Box.Height) is { } face)
                {
                    embeddings.Add(face.Embedding);
                }
                else
                {
                    logger.LogDebug("No face found in the portrait of {Name}", cast[i].Name);
                }
            }

            if (embeddings.Count > 0)
            {
                references.Add(new CastReference(i, embeddings));
            }
        }

        return references;
    }
}
