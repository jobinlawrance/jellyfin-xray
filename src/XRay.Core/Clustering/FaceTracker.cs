using XRay.Core.Faces;
using XRay.Core.Labelling;
using XRay.Core.Media;

namespace XRay.Core.Clustering;

/// <summary>Joins faces across the sampled frames of a shot. Feed it frames in order.</summary>
public sealed class FaceTracker
{
    private readonly List<FaceTrack> _finished = [];
    private List<FaceTrack> _open = [];
    private int _shotIndex = -1;

    /// <summary>Similarity at which two faces in one shot are the same person wherever they stand.</summary>
    public float SameFaceSimilarity { get; init; } = 0.45f;

    /// <summary>Lower similarity accepted when the face has also barely moved.</summary>
    public float SamePlaceSimilarity { get; init; } = 0.25f;

    public float SamePlaceOverlap { get; init; } = 0.3f;

    public void Add(SamplePoint point, IReadOnlyList<DetectedFace> faces)
    {
        if (point.ShotIndex != _shotIndex)
        {
            _finished.AddRange(_open);
            _open = [];
            _shotIndex = point.ShotIndex;
        }

        // Zero means "do not join"; assignment then picks the best overall pairing.
        var scores = new double[faces.Count, _open.Count];
        for (var f = 0; f < faces.Count; f++)
        {
            for (var t = 0; t < _open.Count; t++)
            {
                var similarity = VectorMath.Dot(faces[f].Embedding, _open[t].Embedding);
                var overlap = faces[f].Box.Overlap(_open[t].Last.Face.Box);
                if (similarity >= SameFaceSimilarity || (overlap >= SamePlaceOverlap && similarity >= SamePlaceSimilarity))
                {
                    scores[f, t] = similarity + (0.2 * overlap);
                }
            }
        }

        var assignment = HungarianAssignment.Maximize(scores);
        var started = new List<FaceTrack>();
        for (var f = 0; f < faces.Count; f++)
        {
            var track = assignment[f] >= 0 ? _open[assignment[f]] : null;
            if (track is null)
            {
                track = new FaceTrack();
                started.Add(track);
            }

            track.Add(new FaceSighting(point, faces[f]));
        }

        _open.AddRange(started);
    }

    /// <summary>Returns every track seen. Call once, after the last frame.</summary>
    public IReadOnlyList<FaceTrack> Complete()
    {
        _finished.AddRange(_open);
        _open = [];
        return _finished;
    }
}
