using System.Globalization;

namespace XRay.Core.Media;

/// <summary>Finds shot boundaries with ffmpeg's <c>scdet</c> filter.</summary>
public sealed class ShotDetector(FfmpegOptions options)
{
    private const string TimeKey = "pts_time:";
    private const string DifferenceKey = "lavfi.scd.mafd=";
    private const string ScoreKey = "lavfi.scd.score=";
    private const int ProgressInterval = 500;

    // Frames looked at on each side of a possible weak cut: about a quarter of a second.
    private const int Neighbours = 6;

    /// <summary>scdet score (0-100) above which a frame starts a new shot.</summary>
    public double Threshold { get; init; } = 10;

    /// <summary>
    /// Lower score that still counts when the change stands out from the frames around it. Scores follow
    /// brightness, so cuts in dark scenes are weak.
    /// </summary>
    public double WeakThreshold { get; init; } = 4;

    /// <summary>How many times larger than its neighbours' a weak cut's change must be.</summary>
    public double MinProminence { get; init; } = 3;

    /// <summary>Cuts closer together than this are treated as flashes, not shots.</summary>
    public double MinShotDuration { get; init; } = 0.4;

    /// <summary>Returns contiguous shots covering the whole title.</summary>
    public async Task<IReadOnlyList<TimeRange>> DetectAsync(
        string mediaPath,
        double duration,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var arguments = FfmpegProcess.DecodeArguments(options, mediaPath);

        // A small picture is enough to see a cut and makes scoring cheap. A zero threshold reports every frame,
        // because a weak cut can only be told from movement by looking at the frames around it.
        arguments.AddRange(["-vf", $"{options.ScaleFilter(320, -2)},scdet=threshold=0,metadata=print:file=-"]);
        arguments.AddRange(["-f", "null", "-"]);

        await using var process = FfmpegProcess.Start(options.FfmpegPath, arguments);
        var frames = new List<FrameChange>();
        while (await process.Text.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith("frame:", StringComparison.Ordinal))
            {
                var time = Number(line, TimeKey);
                frames.Add(new FrameChange(time, 0, 0));
                if (frames.Count % ProgressInterval == 0)
                {
                    progress?.Report(Math.Clamp(time / duration, 0, 1));
                }
            }
            else if (frames.Count > 0 && line.StartsWith(DifferenceKey, StringComparison.Ordinal))
            {
                frames[^1] = frames[^1] with { Difference = Number(line, DifferenceKey) };
            }
            else if (frames.Count > 0 && line.StartsWith(ScoreKey, StringComparison.Ordinal))
            {
                frames[^1] = frames[^1] with { Score = Number(line, ScoreKey) };
            }
        }

        await process.EnsureSuccessAsync(cancellationToken).ConfigureAwait(false);
        return ToShots(FindCuts(frames), duration);
    }

    internal IReadOnlyList<double> FindCuts(IReadOnlyList<FrameChange> frames)
    {
        var cuts = new List<double>();
        for (var i = 0; i < frames.Count; i++)
        {
            if (frames[i].Score >= Threshold
                || (frames[i].Score >= WeakThreshold && frames[i].Difference >= MinProminence * TypicalDifferenceAround(frames, i)))
            {
                cuts.Add(frames[i].Time);
            }
        }

        return cuts;
    }

    internal IReadOnlyList<TimeRange> ToShots(IEnumerable<double> cuts, double duration)
    {
        var shots = new List<TimeRange>();
        var start = 0.0;
        foreach (var cut in cuts.Order())
        {
            if (cut - start < MinShotDuration || duration - cut < MinShotDuration)
            {
                continue;
            }

            shots.Add(new TimeRange(start, cut));
            start = cut;
        }

        shots.Add(new TimeRange(start, duration));
        return shots;
    }

    /// <summary>The median, which a neighbouring cut or flash barely moves.</summary>
    private static double TypicalDifferenceAround(IReadOnlyList<FrameChange> frames, int index)
    {
        var around = new List<double>(Neighbours * 2);
        for (var i = Math.Max(0, index - Neighbours); i <= Math.Min(frames.Count - 1, index + Neighbours); i++)
        {
            if (i != index)
            {
                around.Add(frames[i].Difference);
            }
        }

        around.Sort();
        return around.Count == 0 ? 0 : around[around.Count / 2];
    }

    private static double Number(string line, string key)
    {
        var start = line.IndexOf(key, StringComparison.Ordinal);
        return start >= 0 && double.TryParse(line.AsSpan(start + key.Length).Trim(), CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    /// <param name="Difference">Mean change from the previous frame (scdet's <c>mafd</c>).</param>
    /// <param name="Score">scdet's cut score, 0 to 100.</param>
    internal readonly record struct FrameChange(double Time, double Difference, double Score);
}
