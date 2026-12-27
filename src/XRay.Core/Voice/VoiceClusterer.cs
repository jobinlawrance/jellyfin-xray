using XRay.Core.Media;

namespace XRay.Core.Voice;

/// <summary>Samples believed to be one voice.</summary>
public sealed class VoiceCluster
{
    public VoiceCluster(IReadOnlyList<VoiceSample> samples)
    {
        Samples = samples.OrderBy(s => s.Time.Start).ToList();
        Embedding = new float[samples[0].Embedding.Length];
        foreach (var sample in samples)
        {
            VectorMath.AddScaled(Embedding, sample.Embedding, (float)sample.Time.Duration);
        }

        VectorMath.Normalize(Embedding);
        Speech = TimeRange.Merge(Samples.Select(s => s.Time));
        SpeakingTime = Speech.Sum(r => r.Duration);
    }

    public IReadOnlyList<VoiceSample> Samples { get; }

    /// <summary>Unit-length average voice.</summary>
    public float[] Embedding { get; }

    /// <summary>When this voice is heard.</summary>
    public IReadOnlyList<TimeRange> Speech { get; }

    public double SpeakingTime { get; }

    /// <summary>The samples most like the average, which are the best to play to someone.</summary>
    public IEnumerable<VoiceSample> Typical(int count)
        => Samples.OrderByDescending(s => VectorMath.Dot(s.Embedding, Embedding)).Take(count);
}

/// <summary>Average-linkage agglomerative clustering of voice samples, by the nearest-neighbour chain.</summary>
public sealed class VoiceClusterer
{
    /// <summary>Mean similarity below which clusters stay apart.</summary>
    public float MinSimilarity { get; init; } = 0.5f;

    public IReadOnlyList<VoiceCluster> Cluster(IReadOnlyList<VoiceSample> samples)
    {
        var active = samples.Select(s => new Node(s)).ToList();
        var results = new List<VoiceCluster>();
        var chain = new List<Node>();
        while (active.Count > 0)
        {
            if (chain.Count == 0)
            {
                chain.Add(active[^1]);
            }

            var current = chain[^1];
            var previous = chain.Count > 1 ? chain[^2] : null;
            var nearest = previous;
            var best = previous is null ? float.NegativeInfinity : current.SimilarityTo(previous);
            foreach (var candidate in active)
            {
                if (candidate != current && candidate != previous && current.SimilarityTo(candidate) is var similarity && similarity > best)
                {
                    (nearest, best) = (candidate, similarity);
                }
            }

            if (nearest is null || best < MinSimilarity)
            {
                results.Add(new VoiceCluster(current.Samples));
                active.Remove(current);
                chain.RemoveAt(chain.Count - 1);
            }
            else if (nearest == previous)
            {
                chain.RemoveRange(chain.Count - 2, 2);
                active.Remove(current);
                active.Remove(nearest);
                active.Add(Node.Merge(current, nearest));
            }
            else
            {
                chain.Add(nearest);
            }
        }

        return results.OrderByDescending(c => c.SpeakingTime).ToList();
    }

    private sealed class Node
    {
        private readonly float[] _sum;

        public Node(VoiceSample sample)
        {
            Samples = [sample];
            _sum = (float[])sample.Embedding.Clone();
        }

        private Node(List<VoiceSample> samples, float[] sum)
        {
            Samples = samples;
            _sum = sum;
        }

        public List<VoiceSample> Samples { get; }

        public static Node Merge(Node left, Node right)
        {
            var sum = (float[])left._sum.Clone();
            VectorMath.AddScaled(sum, right._sum, 1);
            return new Node([.. left.Samples, .. right.Samples], sum);
        }

        public float SimilarityTo(Node other) => VectorMath.Dot(_sum, other._sum) / (Samples.Count * other.Samples.Count);
    }
}
