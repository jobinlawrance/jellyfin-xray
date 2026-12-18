using XRay.Core.Faces;
using XRay.Core.Media;

namespace XRay.Core.Clustering;

/// <summary>One face in one sampled frame.</summary>
public readonly record struct FaceSighting(SamplePoint Point, DetectedFace Face);

/// <summary>The same face followed through one shot.</summary>
public sealed class FaceTrack
{
    private readonly List<FaceSighting> _sightings = [];
    private float[]? _embedding;

    public IReadOnlyList<FaceSighting> Sightings => _sightings;

    public FaceSighting Last => _sightings[^1];

    /// <summary>The clearest view of the face.</summary>
    public FaceSighting Best => _sightings.MaxBy(s => s.Face.Quality);

    /// <summary>Unit-length average of the sightings, weighted towards clear views.</summary>
    public float[] Embedding => _embedding ??= Average(_sightings.Select(s => (s.Face.Embedding, s.Face.Quality)));

    public void Add(FaceSighting sighting)
    {
        _sightings.Add(sighting);
        _embedding = null;
    }

    internal static float[] Average(IEnumerable<(float[] Vector, float Weight)> items)
    {
        float[]? sum = null;
        foreach (var (vector, weight) in items)
        {
            sum ??= new float[vector.Length];
            VectorMath.AddScaled(sum, vector, weight);
        }

        VectorMath.Normalize(sum ?? throw new ArgumentException("Nothing to average.", nameof(items)));
        return sum;
    }
}
