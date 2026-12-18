using XRay.Core.Imaging;

namespace XRay.Core.Media;

/// <summary>
/// Groups shots into scenes by how they look. A conversation cuts back and forth between the same few views, so
/// a cut with closely matching shots on both sides is inside a scene, and one without is a scene change.
/// </summary>
public sealed class SceneDetector
{
    private const int GridWidth = 64;
    private const int GridHeight = 36;
    private const int TilesAcross = 8;
    private const int TilesDown = 4;
    private const int ColourLevels = 8;
    private const int LooksPerShot = 3;

    private readonly Dictionary<int, List<Look>> _looks = [];

    /// <summary>Shots further apart than this many seconds are not compared.</summary>
    public double MaxLinkGap { get; init; } = 30;

    /// <summary>Likeness across a cut below which a new scene starts. 1 is identical.</summary>
    public double MinLikeness { get; init; } = 0.69;

    /// <summary>Shorter scenes are joined to whichever neighbour looks more alike.</summary>
    public double MinDuration { get; init; } = 20;

    /// <summary>Longer scenes are split at their weakest cut. Dark places look alike and would otherwise run together.</summary>
    public double MaxDuration { get; init; } = 300;

    /// <summary>Records what a shot looks like from one of its sampled frames.</summary>
    public void Add(int shotIndex, RgbFrame frame)
    {
        if (!_looks.TryGetValue(shotIndex, out var looks))
        {
            _looks[shotIndex] = looks = [];
        }

        looks.Add(Look.Of(frame));
    }

    /// <summary>Returns contiguous scenes covering the whole title, each made of whole shots.</summary>
    public IReadOnlyList<TimeRange> Detect(IReadOnlyList<TimeRange> shots)
    {
        if (shots.Count == 0)
        {
            return [];
        }

        var likeness = LikenessAcrossCuts(shots);

        // Indexes of the shots that open a scene, plus the end of the title.
        var starts = Enumerable.Range(0, shots.Count).Where(i => i == 0 || likeness[i] < MinLikeness).Append(shots.Count).ToList();
        JoinShortScenes(shots, likeness, starts);
        SplitLongScenes(shots, likeness, starts);
        return starts.Zip(starts.Skip(1), (first, next) => Span(shots, first, next)).ToList();
    }

    private static TimeRange Span(IReadOnlyList<TimeRange> shots, int first, int next) => new(shots[first].Start, shots[next - 1].End);

    /// <summary>For the cut before each shot, the best match between any nearby pair of shots either side of it.</summary>
    private double[] LikenessAcrossCuts(IReadOnlyList<TimeRange> shots)
    {
        var looks = Enumerable.Range(0, shots.Count).Select(Representative).ToList();
        var likeness = new double[shots.Count];
        for (var i = 0; i < shots.Count; i++)
        {
            for (var j = i + 1; j < shots.Count && shots[j].Start - shots[i].End <= MaxLinkGap; j++)
            {
                var best = looks[i].SelectMany(_ => looks[j], (a, b) => a.LikenessTo(b)).DefaultIfEmpty(0).Max();
                for (var cut = i + 1; cut <= j; cut++)
                {
                    likeness[cut] = Math.Max(likeness[cut], best);
                }
            }
        }

        return likeness;
    }

    /// <summary>A few looks spread over the shot, which may pan or move.</summary>
    private List<Look> Representative(int shotIndex)
        => !_looks.TryGetValue(shotIndex, out var looks) ? []
            : looks.Count <= LooksPerShot ? looks
            : [looks[0], looks[looks.Count / 2], looks[^1]];

    private void JoinShortScenes(IReadOnlyList<TimeRange> shots, double[] likeness, List<int> starts)
    {
        while (starts.Count > 2)
        {
            var shortest = Enumerable.Range(0, starts.Count - 1).MinBy(s => Span(shots, starts[s], starts[s + 1]).Duration);
            if (Span(shots, starts[shortest], starts[shortest + 1]).Duration >= MinDuration)
            {
                return;
            }

            var before = shortest > 0 ? likeness[starts[shortest]] : double.NegativeInfinity;
            var after = shortest + 2 < starts.Count ? likeness[starts[shortest + 1]] : double.NegativeInfinity;
            starts.RemoveAt(before >= after ? shortest : shortest + 1);
        }
    }

    private void SplitLongScenes(IReadOnlyList<TimeRange> shots, double[] likeness, List<int> starts)
    {
        for (var s = 0; s < starts.Count - 1;)
        {
            var (first, next) = (starts[s], starts[s + 1]);
            var cuts = Enumerable.Range(first + 1, next - first - 1)
                .Where(cut => Span(shots, first, cut).Duration >= MinDuration && Span(shots, cut, next).Duration >= MinDuration)
                .ToList();
            if (Span(shots, first, next).Duration > MaxDuration && cuts.Count > 0)
            {
                starts.Insert(s + 1, cuts.MinBy(cut => likeness[cut]));
            }
            else
            {
                s++;
            }
        }
    }

    /// <summary>A frame reduced to how much of each colour it has, and roughly where.</summary>
    private sealed record Look(float[] Colours, float[] Tiles)
    {
        // How strongly a different layout counts against two frames with the same colours.
        private const double LayoutWeight = 1.5;

        public static Look Of(RgbFrame frame)
        {
            var colours = new float[ColourLevels * ColourLevels * ColourLevels];
            var tiles = new float[TilesAcross * TilesDown * 3];
            Span<int> mean = stackalloc int[3];
            for (var y = 0; y < GridHeight; y++)
            {
                for (var x = 0; x < GridWidth; x++)
                {
                    Average(frame, x, y, mean);
                    const int Step = 256 / ColourLevels;
                    colours[(((mean[0] / Step * ColourLevels) + (mean[1] / Step)) * ColourLevels) + (mean[2] / Step)]++;
                    var tile = ((y * TilesDown / GridHeight * TilesAcross) + (x * TilesAcross / GridWidth)) * 3;
                    for (var channel = 0; channel < 3; channel++)
                    {
                        tiles[tile + channel] += mean[channel] / 255f * (TilesAcross * TilesDown) / (GridWidth * GridHeight);
                    }
                }
            }

            // Square roots stop one large flat area, such as a wall, from drowning out everything else.
            for (var i = 0; i < colours.Length; i++)
            {
                colours[i] = MathF.Sqrt(colours[i]);
            }

            VectorMath.Normalize(colours);
            return new Look(colours, tiles);
        }

        public double LikenessTo(Look other)
        {
            var squares = 0.0;
            for (var i = 0; i < Tiles.Length; i++)
            {
                var difference = Tiles[i] - other.Tiles[i];
                squares += difference * difference;
            }

            return VectorMath.Dot(Colours, other.Colours) - (LayoutWeight * Math.Sqrt(squares / Tiles.Length));
        }

        private static void Average(RgbFrame frame, int cellX, int cellY, Span<int> mean)
        {
            var left = cellX * frame.Width / GridWidth;
            var right = Math.Max(left + 1, (cellX + 1) * frame.Width / GridWidth);
            var top = cellY * frame.Height / GridHeight;
            var bottom = Math.Max(top + 1, (cellY + 1) * frame.Height / GridHeight);
            mean.Clear();
            for (var y = top; y < bottom; y++)
            {
                for (var x = left; x < right; x++)
                {
                    var pixel = ((y * frame.Width) + x) * 3;
                    mean[0] += frame.Pixels[pixel];
                    mean[1] += frame.Pixels[pixel + 1];
                    mean[2] += frame.Pixels[pixel + 2];
                }
            }

            var count = (right - left) * (bottom - top);
            for (var channel = 0; channel < 3; channel++)
            {
                mean[channel] /= count;
            }
        }
    }
}
