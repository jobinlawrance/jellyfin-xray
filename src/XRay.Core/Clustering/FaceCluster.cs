using XRay.Core.Media;

namespace XRay.Core.Clustering;

/// <summary>Every track believed to show one person.</summary>
public sealed class FaceCluster
{
    private readonly HashSet<int> _frames;

    public FaceCluster(IReadOnlyList<FaceTrack> tracks)
    {
        Tracks = tracks;
        var sightings = tracks.SelectMany(t => t.Sightings).ToList();
        _frames = sightings.Select(s => s.Point.GridIndex).ToHashSet();
        Embedding = FaceTrack.Average(sightings.Select(s => (s.Face.Embedding, s.Face.Quality)));
        Appearances = TimeRange.Merge(sightings.Select(s => s.Point.Covers), 1e-6);
        ScreenTime = Appearances.Sum(a => a.Duration);
    }

    public IReadOnlyList<FaceTrack> Tracks { get; }

    /// <summary>Unit-length average identity.</summary>
    public float[] Embedding { get; }

    /// <summary>When the person is visible, unsmoothed.</summary>
    public IReadOnlyList<TimeRange> Appearances { get; }

    public double ScreenTime { get; }

    /// <summary>The clearest sighting of each track, best first.</summary>
    public IEnumerable<FaceSighting> BestSightings => Tracks.Select(t => t.Best).OrderByDescending(s => s.Face.Quality);

    /// <summary>True if both were seen in one frame, so they cannot be the same person.</summary>
    public bool SharesFrameWith(FaceCluster other) => _frames.Overlaps(other._frames);
}
