using XRay.Core.Clustering;

namespace XRay.Core.Labelling;

/// <summary>A cast member and the identity vectors of their reference portraits, in billing order.</summary>
public sealed record CastReference(int CastIndex, IReadOnlyList<float[]> Embeddings);

/// <summary>Who a cluster is. <paramref name="Confidence"/> runs from 0 to 1.</summary>
public readonly record struct ClusterLabel(int CastIndex, double Similarity, double Confidence);

/// <summary>Names clusters using only this title's cast.</summary>
public sealed class CastLabeller
{
    /// <summary>Similarity to a portrait below which a cluster stays unnamed.</summary>
    public double MinSimilarity { get; init; } = 0.25;

    /// <summary>Similarity needed to add a further cluster to someone who already has one.</summary>
    public double MinExtraSimilarity { get; init; } = 0.32;

    /// <summary>A cluster may lose its best match to another cluster only for someone this close behind.</summary>
    public double MaxCompromise { get; init; } = 0.08;

    /// <summary>How far billing order may tip a close call. It never creates a match by itself.</summary>
    public double BillingWeight { get; init; } = 0.05;

    /// <returns>A label per cluster, or null where nobody in the cast fits.</returns>
    public IReadOnlyList<ClusterLabel?> Label(IReadOnlyList<FaceCluster> clusters, IReadOnlyList<CastReference> cast)
    {
        var labels = new ClusterLabel?[clusters.Count];
        if (clusters.Count == 0 || cast.Count == 0)
        {
            return labels;
        }

        var similarity = new double[clusters.Count, cast.Count];
        var scores = new double[clusters.Count, cast.Count];
        var longest = clusters.Max(c => c.ScreenTime);
        for (var c = 0; c < clusters.Count; c++)
        {
            for (var p = 0; p < cast.Count; p++)
            {
                similarity[c, p] = cast[p].Embeddings.Max(e => (double)VectorMath.Dot(clusters[c].Embedding, e));
            }

            var best = Enumerable.Range(0, cast.Count).Max(p => similarity[c, p]);
            for (var p = 0; p < cast.Count; p++)
            {
                if (similarity[c, p] >= MinSimilarity && similarity[c, p] >= best - MaxCompromise)
                {
                    // People with a lot of screen time tend to be billed high.
                    var prior = BillingWeight * (clusters[c].ScreenTime / longest) / (1 + (cast[p].CastIndex / 5.0));
                    scores[c, p] = similarity[c, p] + prior;
                }
            }
        }

        var assignment = HungarianAssignment.Maximize(scores);
        for (var c = 0; c < clusters.Count; c++)
        {
            if (assignment[c] >= 0)
            {
                labels[c] = CreateLabel(c, assignment[c]);
            }
        }

        // One person often splits into several clusters (a disguise, a flashback), so the leftovers may join
        // someone already named, as long as the two are never on screen together.
        foreach (var c in Enumerable.Range(0, clusters.Count).Where(c => labels[c] is null))
        {
            var p = Enumerable.Range(0, cast.Count).MaxBy(p => similarity[c, p]);
            var sharesFrame = Enumerable.Range(0, clusters.Count)
                .Any(other => labels[other]?.CastIndex == cast[p].CastIndex && clusters[other].SharesFrameWith(clusters[c]));
            if (similarity[c, p] >= MinExtraSimilarity && !sharesFrame)
            {
                labels[c] = CreateLabel(c, p);
            }
        }

        return labels;

        ClusterLabel CreateLabel(int c, int p)
        {
            var runnerUp = Enumerable.Range(0, cast.Count).Where(o => o != p).Select(o => similarity[c, o]).DefaultIfEmpty(0).Max();
            return new ClusterLabel(cast[p].CastIndex, similarity[c, p], Confidence(similarity[c, p], similarity[c, p] - runnerUp));
        }
    }

    /// <summary>High only when the match is both strong and clearly ahead of the next person.</summary>
    internal static double Confidence(double similarity, double margin)
        => Math.Clamp((similarity - 0.15) / 0.35, 0, 1) * Math.Clamp(0.5 + (margin * 2.5), 0, 1);
}
