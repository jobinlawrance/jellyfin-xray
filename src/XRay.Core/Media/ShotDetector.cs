using System.Globalization;

namespace XRay.Core.Media;

/// <summary>Finds shot boundaries with ffmpeg's <c>scdet</c> filter.</summary>
public sealed class ShotDetector(FfmpegOptions options)
{
    private const string TimeKey = "lavfi.scd.time=";

    /// <summary>scdet score (0-100) above which a frame starts a new shot.</summary>
    public double Threshold { get; init; } = 10;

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
        var threshold = Threshold.ToString(CultureInfo.InvariantCulture);

        // A small picture is enough to see a cut and makes scoring cheap.
        arguments.AddRange(["-vf", $"{options.ScaleFilter(320, -2)},scdet=threshold={threshold},metadata=print:key=lavfi.scd.time:file=-"]);
        arguments.AddRange(["-f", "null", "-"]);

        await using var process = FfmpegProcess.Start(options.FfmpegPath, arguments);
        var cuts = new List<double>();
        while (await process.Text.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith(TimeKey, StringComparison.Ordinal)
                && double.TryParse(line.AsSpan(TimeKey.Length), CultureInfo.InvariantCulture, out var time))
            {
                cuts.Add(time);
                progress?.Report(Math.Min(1, time / duration));
            }
        }

        await process.EnsureSuccessAsync(cancellationToken).ConfigureAwait(false);
        return ToShots(cuts, duration);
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
}
