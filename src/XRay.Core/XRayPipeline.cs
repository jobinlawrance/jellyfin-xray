using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using XRay.Core.Clustering;
using XRay.Core.Faces;
using XRay.Core.Imaging;
using XRay.Core.Labelling;
using XRay.Core.Media;
using XRay.Core.Models;
using XRay.Core.Voice;

namespace XRay.Core;

/// <summary>A cast member with paths to their portrait images.</summary>
public sealed record CastMember(string Name, string? Role, string? TmdbId, string? JellyfinId, IReadOnlyList<string> Portraits);

/// <param name="MediaPath">The video file.</param>
/// <param name="Cast">This title's cast in billing order, including an episode's guest stars.</param>
/// <param name="Skip">Ranges to ignore, such as intros and recaps.</param>
/// <param name="ProgressPath">
/// Where to note what has been seen so far, so a stopped analysis carries on from there, or null to always start
/// afresh. Kept after the result is saved, for later improvements, unless the caller deletes it.
/// </param>
/// <param name="KeepFrames">Also keep the frames looked at, beside the progress, for newer models to look at again.</param>
/// <param name="MorePortraits">
/// Returns paths of further portraits of a cast member. Asked only about people who may be one of the faces that the
/// given portraits leave in doubt.
/// </param>
public sealed record AnalysisRequest(
    string MediaPath,
    IReadOnlyList<CastMember> Cast,
    IReadOnlyList<TimeRange> Skip,
    string? ProgressPath = null,
    Func<CastMember, CancellationToken, Task<IReadOnlyList<string>>>? MorePortraits = null,
    AudioTrack? Audio = null,
    bool KeepFrames = false);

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

    // Names less certain than this are worth a second look.
    private const double SureConfidence = 0.4;

    // Someone seen for less than this many seconds is not worth fetching anything for.
    private const double MinDoubtfulTime = 10;

    // Most people to fetch portraits of for one title.
    private const int MaxLookedUp = 10;

    // Someone this unlike every doubtful face is not one of them.
    private const double MinLikeness = 0.1;

    // Portraits less alike than this are probably not of the same person.
    private const double MinPortraitLikeness = 0.25;

    // By path, with null where no face was found. Every episode of a series has mostly the same cast.
    private readonly Dictionary<string, float[]?> _portraits = [];

    /// <summary>Width frames are scaled to. Wider keeps smaller faces but costs memory.</summary>
    public int FrameWidth { get; init; } = 1280;

    /// <summary>Faces whose raw vector is shorter than this are too unclear to identify anyone.</summary>
    public float MinFaceQuality { get; init; } = 10;

    /// <summary>
    /// Listens for voices too (beta) when set and the request names an audio track. The audio is read in the same
    /// run as the video.
    /// </summary>
    public VoiceAnalyzer? Voices { get; init; }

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

        using var frames = KeptFramesFor(request, log, media);

        var recording = Voices is not null && request.Audio is not null ? new AudioRecording(AudioFolder(request)) : null;
        if (log.Frames.Count == 0)
        {
            recording?.Clear();
        }

        var decoder = ffmpeg;
        while (true)
        {
            try
            {
                await WatchAsync(decoder, request, log, frames, video.Duration, width, height, progress, recording, cancellationToken).ConfigureAwait(false);
                break;
            }
            catch (InvalidDataException ex) when (decoder.VaapiDevice is not null)
            {
                // Not every GPU decodes every codec, and rotated video needs a software filter.
                logger.LogWarning("{Path}: GPU decoding failed, carrying on with the CPU. {Error}", request.MediaPath, ex.Message);
                decoder = decoder with { VaapiDevice = null };
            }
            catch (InvalidDataException ex) when (recording is not null)
            {
                // Damaged audio must not stop the faces; the voices get another try on their own afterwards.
                logger.LogWarning("{Path}: reading the audio with the video failed, carrying on without it. {Error}", request.MediaPath, ex.Message);
                recording.Clear();
                recording = null;
            }
        }

        logger.LogInformation(
            "{Path}: {Frames} frames watched in {Seconds:F1} s",
            request.MediaPath,
            log.Frames.Count,
            Stopwatch.GetElapsedTime(started).TotalSeconds);
        progress?.Report(1);
        return await ConcludeAsync(request, media, video.Duration, log.Frames, references, width, height, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Groups and names the faces again from the analysis data kept from <paramref name="previous"/>, without reading
    /// the video, so that a newer version's improvements reach it. Returns null if no usable data was kept: none, from
    /// another file, from older models, or not covering the title.
    /// </summary>
    public async Task<XRayDocument?> ReconcludeAsync(XRayDocument previous, AnalysisRequest request, CancellationToken cancellationToken)
    {
        if (request.ProgressPath is null || !File.Exists(request.ProgressPath))
        {
            return null;
        }

        var started = Stopwatch.GetTimestamp();
        var media = MediaFingerprint.Of(request.MediaPath);
        using var log = WatchLog.Open(request.ProgressPath, media);
        if (!WatchLog.Covers(log.Frames, previous.Duration))
        {
            return null;
        }

        var references = await EmbedCastAsync(request.Cast, cancellationToken).ConfigureAwait(false);
        var video = await VideoInfo.ProbeAsync(ffmpeg, request.MediaPath, cancellationToken).ConfigureAwait(false);
        var (width, height) = video.FitWidth(FrameWidth);
        var document = await ConcludeAsync(request, media, video.Duration, log.Frames, references, width, height, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("{Path}: improved from kept analysis data in {Seconds:F1} s", request.MediaPath, Stopwatch.GetElapsedTime(started).TotalSeconds);
        return document;
    }

    /// <summary>
    /// Looks again at the frames kept from <paramref name="previous"/>'s analysis with the current models, without
    /// reading the video, so that a newer version's improvements reach it. Carries on where a stopped run left off.
    /// Returns null if no usable frames were kept: none, from another file, or not covering the title.
    /// </summary>
    public async Task<XRayDocument?> RedetectAsync(
        XRayDocument previous,
        AnalysisRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (FramesPathOf(request.ProgressPath) is not { } framesPath || !File.Exists(framesPath))
        {
            return null;
        }

        var started = Stopwatch.GetTimestamp();
        var media = MediaFingerprint.Of(request.MediaPath);
        using var frames = FrameStore.Open(framesPath, media);
        if (!FrameStore.Covers(frames.Times, previous.Duration))
        {
            return null;
        }

        var references = await EmbedCastAsync(request.Cast, cancellationToken).ConfigureAwait(false);
        var redoPath = request.ProgressPath + ".redo";
        IReadOnlyList<WatchedFrame> seen;
        int width = 0, height = 0;
        using (var log = WatchLog.Open(redoPath, media))
        {
            foreach (var frame in frames.Read(log.Frames.Count == 0 ? double.NegativeInfinity : log.Frames[^1].Time))
            {
                (width, height) = (frame.Width, frame.Height);
                await LookAsync(frame, request.Skip, log, null, cancellationToken).ConfigureAwait(false);
                progress?.Report(Math.Min(1, frame.Time / previous.Duration));
            }

            seen = log.Frames;
        }

        if (width == 0)
        {
            (width, height) = frames.Read().Select(f => (f.Width, f.Height)).First();
        }

        var result = await ConcludeAsync(request, media, previous.Duration, seen, references, width, height, cancellationToken).ConfigureAwait(false);

        // What the current models saw replaces what older ones did, for later improvements to build on. Only now, so
        // a stop before here carries on from the redo log.
        File.Move(redoPath, request.ProgressPath!, overwrite: true);
        logger.LogInformation(
            "{Path}: {Frames} kept frames looked at again in {Seconds:F1} s",
            request.MediaPath,
            seen.Count,
            Stopwatch.GetElapsedTime(started).TotalSeconds);
        return result;
    }

    // Frames are kept only from the start: carrying on a run begun without keeping them would keep only the rest,
    // and looking at those again would lose what was found in the first part.
    private static FrameStore? KeptFramesFor(AnalysisRequest request, WatchLog log, MediaFingerprint media)
    {
        if (!request.KeepFrames || FramesPathOf(request.ProgressPath) is not { } path)
        {
            return null;
        }

        var frames = FrameStore.Open(path, media);
        if (log.Frames.Count > 0 && (frames.Times.Count == 0 || frames.Times[0] > log.Frames[0].Time))
        {
            frames.Dispose();
            File.Delete(path);
            return null;
        }

        return frames;
    }

    /// <summary>Where frames kept for <paramref name="progressPath"/> are.</summary>
    public static string? FramesPathOf(string? progressPath) => progressPath is null ? null : progressPath + ".frames";

    /// <summary>
    /// Adds voices (beta) to a full result, learned from its faces, so apply fixes first. Uses the audio recorded
    /// while <see cref="AnalyzeAsync"/> read the video when it covers the title, else reads the audio now. Returns the
    /// document unchanged if voices are off, the request names no audio track, or listening fails.
    /// </summary>
    public async Task<XRayDocument> AddVoicesAsync(XRayDocument document, AnalysisRequest request, CancellationToken cancellationToken)
    {
        if (Voices is null || request.Audio is null)
        {
            return document;
        }

        // Kept if this is cancelled, for the next run to carry on with.
        var recording = new AudioRecording(AudioFolder(request));
        document = await ListenAsync(document, request, recording, cancellationToken).ConfigureAwait(false);
        recording.Clear();
        return document;
    }

    /// <summary>Where audio recorded for <paramref name="request"/> is kept until its voices are done.</summary>
    public static string? AudioFolderOf(string? progressPath) => progressPath is null ? null : progressPath + ".audio";

    private static string AudioFolder(AnalysisRequest request)
        => AudioFolderOf(request.ProgressPath)
            ?? Path.Combine(Path.GetTempPath(), "xray-audio-" + ((uint)request.MediaPath.GetHashCode(StringComparison.Ordinal)).ToString("x8", CultureInfo.InvariantCulture));

    /// <summary>
    /// Names voices from the faces in <paramref name="document"/>. Uses the audio recorded with the video if it covers
    /// the title, else reads it now. Failing leaves the faces as they were.
    /// </summary>
    private async Task<XRayDocument> ListenAsync(XRayDocument document, AnalysisRequest request, AudioRecording recording, CancellationToken cancellationToken)
    {
        var voices = Voices!;
        var track = request.Audio!;
        var started = Stopwatch.GetTimestamp();
        try
        {
            // Covered unless the earlier part of a resumed analysis ran without voices, or the audio failed.
            var audio = recording.Recorded >= document.Duration * 0.9
                ? await recording.AssembleAsync(document.Duration, cancellationToken).ConfigureAwait(false)
                : null;
            if (audio is null)
            {
                logger.LogInformation("{Path}: reading audio track {Track} for voices", request.MediaPath, track.Index);
                audio = await AudioReader.ReadAsync(ffmpeg, request.MediaPath, track, document.Duration, cancellationToken).ConfigureAwait(false);
            }

            Func<TimeSpan, CancellationToken, Task>? pause = throttle is null ? null : throttle.PauseAsync;
            var (samples, speech) = await voices.ListenAsync(audio, pause, cancellationToken).ConfigureAwait(false);

            // Intros and recaps are skipped for faces, so their songs and narrators teach nobody's voice either.
            samples = samples.Where(sample => !request.Skip.Any(range => range.Contains(sample.Time.Start))).ToList();
            var result = new VoiceMatcher().Match(samples, document, track.Index, track.Language, speech);
            logger.LogInformation(
                "{Path}: {Speech:F0} s of speech, {Voices} voices learned, {Named:F0} s named, in {Seconds:F1} s",
                request.MediaPath,
                speech,
                result.People.Count,
                result.Segments.Where(s => s.PersonId is not null).Sum(s => s.End - s.Start),
                Stopwatch.GetElapsedTime(started).TotalSeconds);
            return document with { Voices = result };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "{Path}: listening for voices failed; the faces are kept", request.MediaPath);
            return document;
        }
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
            await LookAsync(frame, request.Skip, log, null, cancellationToken).ConfigureAwait(false);
            progress?.Report(Math.Min(1, frame.Time / video.Duration));
        }

        progress?.Report(1);

        // The full analysis looks up whoever is still in doubt.
        var document = await ConcludeAsync(request with { MorePortraits = null }, media, video.Duration, log.Frames, references, width, height, cancellationToken)
            .ConfigureAwait(false);
        return document with { Preview = true };
    }

    /// <summary>
    /// Names the faces in a full result again, such as after its cast has grown, without reading the video. The answer
    /// has no corrections: see <see cref="CastUpdate"/>.
    /// </summary>
    /// <returns>Null if the result was made by a version that did not save what faces look like.</returns>
    public async Task<XRayDocument?> RenameAsync(XRayDocument document, AnalysisRequest request, CancellationToken cancellationToken)
    {
        if (!CanRename(document))
        {
            return null;
        }

        var references = await EmbedCastAsync(request.Cast, cancellationToken).ConfigureAwait(false);
        var clusters = document.Clusters.Select(c => new FaceCluster(FaceSignature.ToVector(c.Signature!), c.Appearances)).ToList();
        var labels = await LabelAsync(request, references, clusters, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("{Path}: {Named} of {Clusters} clusters named from the new cast", request.MediaPath, labels.Count(l => l is not null), clusters.Count);
        return document with
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            People = PeopleOf(request.Cast),
            Clusters = document.Clusters.Select((c, i) => Named(c, labels[i]) with { Corrected = false }).ToList(),

            // Learned from the old names: listened to again.
            Voices = null
        };
    }

    /// <summary>Whether <see cref="RenameAsync"/> can do anything with a result.</summary>
    public static bool CanRename(XRayDocument document) => !document.Preview && document.Clusters.All(c => c.Signature is not null);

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
    private async Task<XRayDocument> ConcludeAsync(
        AnalysisRequest request,
        MediaFingerprint media,
        double duration,
        IReadOnlyList<WatchedFrame> frames,
        IReadOnlyList<CastReference> references,
        int width,
        int height,
        CancellationToken cancellationToken)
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
        var labels = await LabelAsync(request, references, clusters, cancellationToken).ConfigureAwait(false);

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
            Level = Improvements.Current,
            Duration = duration,
            Media = media,
            People = PeopleOf(request.Cast),
            Scenes = scenes.Select(Rounded).ToList(),
            Clusters = clusters.Select((cluster, i) => Describe(i, cluster, labels[i], width, height)).ToList()
        };
    }

    private static List<XRayPerson> PeopleOf(IReadOnlyList<CastMember> cast)
        => cast.Select((p, i) => new XRayPerson(i, p.Name, p.Role, p.TmdbId, p.JellyfinId)).ToList();

    private static XRayCluster Named(XRayCluster cluster, ClusterLabel? label) => cluster with
    {
        PersonId = label?.CastIndex,
        Confidence = Math.Round(label?.Confidence ?? 0, 3),
        Similarity = Math.Round(label?.Similarity ?? 0, 3)
    };

    private async Task<IReadOnlyList<ClusterLabel?>> LabelAsync(
        AnalysisRequest request,
        IReadOnlyList<CastReference> references,
        IReadOnlyList<FaceCluster> clusters,
        CancellationToken cancellationToken)
    {
        var labels = new CastLabeller().Label(clusters, references);
        return request.MorePortraits is { } find
            && await AddPortraitsAsync(request.Cast, references, clusters, labels, find, cancellationToken).ConfigureAwait(false) is { } better
            ? new CastLabeller().Label(clusters, better)
            : labels;
    }

    /// <summary>Looks at the frames the log does not have yet.</summary>
    private async Task WatchAsync(
        FfmpegOptions decoder,
        AnalysisRequest request,
        WatchLog log,
        FrameStore? frames,
        double duration,
        int width,
        int height,
        IProgress<double>? progress,
        AudioRecording? recording,
        CancellationToken cancellationToken)
    {
        var reader = new FrameReader(decoder);
        var choice = await reader.ChooseAsync(request.MediaPath, duration, cancellationToken).ConfigureAwait(false);
        var start = log.Frames.Count == 0 ? 0 : log.Frames[^1].Time + (choice == FrameChoice.Steady ? reader.Interval : 0.1);
        if (start >= duration)
        {
            return;
        }

        var audio = recording is not null && request.Audio is { } track ? (track, recording.PartFrom(start)) : ((AudioTrack, string)?)null;
        await foreach (var frame in reader.ReadAsync(request.MediaPath, choice, start, width, height, cancellationToken, audio).ConfigureAwait(false))
        {
            // Seeking is not exact in every format.
            if (log.Frames.Count > 0 && frame.Time <= log.Frames[^1].Time)
            {
                continue;
            }

            await LookAsync(frame, request.Skip, log, frames, cancellationToken).ConfigureAwait(false);
            progress?.Report(Math.Min(1, frame.Time / duration));
        }
    }

    private async Task LookAsync(RgbFrame frame, IReadOnlyList<TimeRange> skip, WatchLog log, FrameStore? frames, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();

        // Every frame, intros too: they may be found only later. Kept before it is logged, so a stop in between leaves
        // the frame kept, and carrying on doesn't keep it twice.
        frames?.Add(frame);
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
            var embeddings = await EmbedPortraitsAsync(cast[i].Name, cast[i].Portraits, cancellationToken).ConfigureAwait(false);
            if (embeddings.Count > 0)
            {
                references.Add(new CastReference(i, embeddings));
            }
        }

        return references;
    }

    private async Task<List<float[]>> EmbedPortraitsAsync(string name, IReadOnlyList<string> portraits, CancellationToken cancellationToken)
    {
        var embeddings = new List<float[]>();
        foreach (var path in portraits)
        {
            if (_portraits.TryGetValue(path, out var known))
            {
                if (known is not null)
                {
                    embeddings.Add(known);
                }

                continue;
            }

            var started = Stopwatch.GetTimestamp();
            if (ImageLoader.Load(path) is not { } image)
            {
                logger.LogWarning("Could not read the portrait of {Name} at {Path}", name, path);
                continue;
            }

            var faces = await analyzer.AnalyzeAsync(image, cancellationToken).ConfigureAwait(false);
            var face = faces.MaxBy(f => f.Box.Width * f.Box.Height);
            _portraits[path] = face?.Embedding;
            if (face is not null)
            {
                embeddings.Add(face.Embedding);
            }
            else
            {
                logger.LogDebug("No face found in the portrait of {Name}", name);
            }

            if (throttle is not null)
            {
                await throttle.PauseAsync(Stopwatch.GetElapsedTime(started), cancellationToken).ConfigureAwait(false);
            }
        }

        return embeddings;
    }

    /// <summary>
    /// Gets further portraits of the people most likely to be one of the faces still in doubt. Returns all references
    /// with those added, or null if there is nothing new.
    /// </summary>
    private async Task<IReadOnlyList<CastReference>?> AddPortraitsAsync(
        IReadOnlyList<CastMember> cast,
        IReadOnlyList<CastReference> references,
        IReadOnlyList<FaceCluster> clusters,
        IReadOnlyList<ClusterLabel?> labels,
        Func<CastMember, CancellationToken, Task<IReadOnlyList<string>>> find,
        CancellationToken cancellationToken)
    {
        var doubtful = clusters.Where((c, i) => c.ScreenTime >= MinDoubtfulTime && (labels[i]?.Confidence ?? 0) < SureConfidence).ToList();
        if (doubtful.Count == 0)
        {
            return null;
        }

        var known = references.ToDictionary(r => r.CastIndex, r => r.Embeddings);
        var candidates = Enumerable.Range(0, cast.Count)
            .Select(i => (Index: i, Likeness: known.TryGetValue(i, out var embeddings)
                ? doubtful.Max(c => embeddings.Max(e => (double)VectorMath.Dot(c.Embedding, e)))
                : double.MaxValue))
            .Where(c => c.Likeness >= MinLikeness)
            .OrderByDescending(c => c.Likeness)
            .Take(MaxLookedUp)
            .ToList();
        var added = 0;
        foreach (var (index, _) in candidates)
        {
            var paths = await find(cast[index], cancellationToken).ConfigureAwait(false);
            var embeddings = known.TryGetValue(index, out var before) ? before.ToList() : [];
            foreach (var embedding in await EmbedPortraitsAsync(cast[index].Name, paths, cancellationToken).ConfigureAwait(false))
            {
                // Some pictures are filed under the wrong person. The first one has to be trusted.
                if (embeddings.Count == 0 || embeddings.Max(e => (double)VectorMath.Dot(e, embedding)) >= MinPortraitLikeness)
                {
                    embeddings.Add(embedding);
                    added++;
                }
            }

            if (embeddings.Count > 0)
            {
                known[index] = embeddings;
            }
        }

        logger.LogInformation("{Doubtful} faces in doubt, so {Portraits} more portraits of {People} people were compared", doubtful.Count, added, candidates.Count);
        return added == 0 ? null : known.OrderBy(k => k.Key).Select(k => new CastReference(k.Key, k.Value)).ToList();
    }
}
