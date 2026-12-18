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
public sealed record AnalysisRequest(string MediaPath, IReadOnlyList<CastMember> Cast, IReadOnlyList<TimeRange> Skip);

/// <summary>Lets the host slow the pipeline down while the server is busy.</summary>
public interface IWorkThrottle
{
    /// <summary>Called after each frame with the time it took; returns when the next may start.</summary>
    Task PauseAsync(TimeSpan lastWork, CancellationToken cancellationToken);
}

/// <summary>Works out who is on screen, and when, for one title.</summary>
public sealed class XRayPipeline(IFaceAnalyzer analyzer, FfmpegOptions ffmpeg, ILogger logger, IWorkThrottle? throttle = null)
{
    /// <summary>The part of the reported progress spent finding shots, before any faces are looked at.</summary>
    public const double ShotShare = 0.25;
    private const int MaxThumbnails = 10;

    /// <summary>Width frames are scaled to. Wider keeps smaller faces but costs memory.</summary>
    public int FrameWidth { get; init; } = 1280;

    /// <summary>Faces whose raw vector is shorter than this are too unclear to identify anyone.</summary>
    public float MinFaceQuality { get; init; } = 10;

    public async Task<XRayDocument> AnalyzeAsync(
        AnalysisRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var fingerprint = MediaFingerprint.Of(request.MediaPath);
        var references = await EmbedCastAsync(request.Cast, cancellationToken).ConfigureAwait(false);
        var video = await VideoInfo.ProbeAsync(ffmpeg, request.MediaPath, cancellationToken).ConfigureAwait(false);

        var (width, height) = video.FitWidth(FrameWidth);
        IReadOnlyList<FaceTrack> tracks;
        IReadOnlyList<TimeRange> scenes;
        try
        {
            (tracks, scenes) = await WatchAsync(ffmpeg, request, video.Duration, width, height, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException ex) when (ffmpeg.VaapiDevice is not null)
        {
            // Not every GPU decodes every codec, and rotated video needs a software filter.
            logger.LogWarning("{Path}: GPU decoding failed, starting again on the CPU. {Error}", request.MediaPath, ex.Message);
            (tracks, scenes) = await WatchAsync(ffmpeg with { VaapiDevice = null }, request, video.Duration, width, height, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        var clusters = new TrackClusterer().Cluster(tracks);
        var labels = new CastLabeller().Label(clusters, references);
        logger.LogInformation(
            "{Path}: {Tracks} face tracks in {Clusters} clusters, {Named} of them named",
            request.MediaPath,
            tracks.Count,
            clusters.Count,
            labels.Count(l => l is not null));

        progress?.Report(1);
        return new XRayDocument
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Duration = video.Duration,
            Media = fingerprint,
            People = request.Cast.Select((p, i) => new XRayPerson(i, p.Name, p.Role, p.TmdbId, p.JellyfinId)).ToList(),
            Scenes = scenes.Select(Rounded).ToList(),
            Clusters = clusters.Select((cluster, i) => Describe(i, cluster, labels[i], width, height)).ToList()
        };
    }

    private static XRayCluster Describe(int id, FaceCluster cluster, ClusterLabel? label, int width, int height)
    {
        var thumbnails = cluster.BestSightings
            .DistinctBy(s => s.Point.ShotIndex)
            .Take(MaxThumbnails)
            .Select(s => new XRayThumbnail(
                s.Point.Time,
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
            cluster.Appearances.Select(Rounded).ToList());
    }

    private static TimeRange Rounded(TimeRange range) => new(Math.Round(range.Start, 3), Math.Round(range.End, 3));

    /// <summary>The two passes over the video: find the shots, then follow the faces in each.</summary>
    private async Task<(IReadOnlyList<FaceTrack> Tracks, IReadOnlyList<TimeRange> Scenes)> WatchAsync(
        FfmpegOptions decoder,
        AnalysisRequest request,
        double duration,
        int width,
        int height,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var shotProgress = progress is null ? null : new InlineProgress(value => progress.Report(value * ShotShare));
        var shots = await new ShotDetector(decoder)
            .DetectAsync(request.MediaPath, duration, shotProgress, cancellationToken)
            .ConfigureAwait(false);
        var plan = SamplePlan.Create(shots, skip: request.Skip);
        logger.LogInformation(
            "{Path}: {Shots} shots found in {Seconds:F1} s, {Samples} frames to analyse",
            request.MediaPath,
            shots.Count,
            Stopwatch.GetElapsedTime(started).TotalSeconds,
            plan.Points.Count);

        started = Stopwatch.GetTimestamp();
        var sceneDetector = new SceneDetector();
        var tracks = await TrackFacesAsync(decoder, request.MediaPath, plan, sceneDetector, width, height, progress, cancellationToken)
            .ConfigureAwait(false);
        var scenes = sceneDetector.Detect(shots);
        logger.LogInformation(
            "{Path}: faces followed in {Seconds:F1} s, {Scenes} scenes",
            request.MediaPath,
            Stopwatch.GetElapsedTime(started).TotalSeconds,
            scenes.Count);
        return (tracks, scenes);
    }

    private async Task<IReadOnlyList<FaceTrack>> TrackFacesAsync(
        FfmpegOptions decoder,
        string mediaPath,
        SamplePlan plan,
        SceneDetector scenes,
        int width,
        int height,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var tracker = new FaceTracker();
        var done = 0;
        await foreach (var (point, frame) in new FrameSampler(decoder)
            .ReadAsync(mediaPath, plan, width, height, cancellationToken)
            .ConfigureAwait(false))
        {
            var started = Stopwatch.GetTimestamp();
            scenes.Add(point.ShotIndex, frame);
            var faces = await analyzer.AnalyzeAsync(frame, cancellationToken).ConfigureAwait(false);
            tracker.Add(point, faces.Where(f => f.Quality >= MinFaceQuality).ToList());
            done++;
            progress?.Report(ShotShare + ((1 - ShotShare) * done / plan.Points.Count));
            if (throttle is not null)
            {
                await throttle.PauseAsync(Stopwatch.GetElapsedTime(started), cancellationToken).ConfigureAwait(false);
            }
        }

        if (done < plan.Points.Count)
        {
            logger.LogWarning("{Path} ended early: got {Done} of {Planned} frames", mediaPath, done, plan.Points.Count);
        }

        return tracker.Complete();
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

    /// <summary>Unlike <see cref="Progress{T}"/>, reports on the calling thread and so in order.</summary>
    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
