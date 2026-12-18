using XRay.Core.Faces;
using XRay.Core.Media;

namespace XRay.Core.Clustering;

/// <summary>One face in one analysed frame.</summary>
public sealed record FaceSighting(SamplePoint Point, DetectedFace Face);

/// <summary>Every sighting believed to show one person.</summary>
public sealed class FaceCluster
{
    private readonly HashSet<int> _frames;

    public FaceCluster(IReadOnlyList<FaceSighting> sightings)
    {
        Sightings = sightings;
        _frames = sightings.Select(s => s.Point.Index).ToHashSet();
        Embedding = new float[sightings[0].Face.Embedding.Length];
        foreach (var sighting in sightings)
        {
            // Clear faces say more about identity than blurred ones.
            VectorMath.AddScaled(Embedding, sighting.Face.Embedding, sighting.Face.Quality);
        }

        VectorMath.Normalize(Embedding);
        Appearances = TimeRange.Merge(sightings.Select(s => s.Point.Covers), 1e-6);
        ScreenTime = Appearances.Sum(a => a.Duration);
    }

    public IReadOnlyList<FaceSighting> Sightings { get; }

    /// <summary>Unit-length average identity.</summary>
    public float[] Embedding { get; }

    /// <summary>When the person is visible, unsmoothed.</summary>
    public IReadOnlyList<TimeRange> Appearances { get; }

    public double ScreenTime { get; }

    /// <summary>True if both were seen in one frame, so they cannot be the same person.</summary>
    public bool SharesFrameWith(FaceCluster other) => _frames.Overlaps(other._frames);
}
