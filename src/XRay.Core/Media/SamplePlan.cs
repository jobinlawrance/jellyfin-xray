namespace XRay.Core.Media;

/// <summary>
/// One frame to analyse: its position on the sampling grid, the shot it belongs to, and the slice of that shot
/// it stands for.
/// </summary>
public readonly record struct SamplePoint(int GridIndex, double Time, int ShotIndex, TimeRange Covers);

/// <summary>
/// Chooses which frames to analyse. Times sit on a fixed grid so ffmpeg can pick them by exact frame number,
/// whatever the source frame rate.
/// </summary>
public sealed class SamplePlan
{
    /// <summary>Grid resolution in frames per second.</summary>
    public const int GridRate = 8;

    private SamplePlan(IReadOnlyList<SamplePoint> points) => Points = points;

    public IReadOnlyList<SamplePoint> Points { get; }

    /// <param name="shots">Contiguous shots in order.</param>
    /// <param name="interval">Target seconds between samples inside a shot; every shot gets at least one.</param>
    /// <param name="maxPerShot">Cap for very long takes.</param>
    /// <param name="skip">Ranges to leave out, such as intros and recaps.</param>
    public static SamplePlan Create(
        IReadOnlyList<TimeRange> shots,
        double interval = 2,
        int maxPerShot = 30,
        IReadOnlyList<TimeRange>? skip = null)
    {
        var points = new List<SamplePoint>();
        var lastIndex = -1;
        for (var shotIndex = 0; shotIndex < shots.Count; shotIndex++)
        {
            var shot = shots[shotIndex];
            var count = Math.Clamp((int)Math.Ceiling(shot.Duration / interval), 1, maxPerShot);
            for (var i = 0; i < count; i++)
            {
                // Centre each sample in its slice, which also keeps it clear of the cut itself.
                var ideal = shot.Start + (shot.Duration * (i + 0.5) / count);
                var index = (int)Math.Floor(ideal * GridRate);
                var time = (double)index / GridRate;
                if (time < shot.Start)
                {
                    time = (double)++index / GridRate;
                }

                if (index <= lastIndex || time >= shot.End || (skip?.Any(range => range.Contains(time)) ?? false))
                {
                    continue;
                }

                var covers = new TimeRange(
                    shot.Start + (shot.Duration * i / count),
                    shot.Start + (shot.Duration * (i + 1) / count));
                points.Add(new SamplePoint(index, time, shotIndex, covers));
                lastIndex = index;
            }
        }

        return new SamplePlan(points);
    }
}
