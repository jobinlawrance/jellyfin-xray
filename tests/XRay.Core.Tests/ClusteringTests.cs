using XRay.Core.Clustering;
using XRay.Core.Faces;

namespace XRay.Core.Tests;

public class ClusteringTests
{
    [Fact]
    public void Clusterer_RecoversIdentitiesFromNoisySightings()
    {
        var random = new Random(1);
        var people = Enumerable.Range(0, 12).Select(_ => TestData.Identity(random)).ToList();
        var owner = new Dictionary<FaceSighting, int>();
        for (var i = 0; i < 300; i++)
        {
            owner.Add(TestData.Sighting(TestData.View(people[i % 12], random), i), i % 12);
        }

        var clusters = new FaceClusterer().Cluster([.. owner.Keys]);

        Assert.Equal(12, clusters.Count);
        Assert.All(clusters, cluster => Assert.Single(cluster.Sightings.Select(t => owner[t]).Distinct()));
        Assert.Equal(300, clusters.Sum(c => c.Sightings.Count));
    }

    [Fact]
    public void Clusterer_MatchesBruteForceMerging()
    {
        var random = new Random(7);
        var people = Enumerable.Range(0, 6).Select(_ => TestData.Identity(random)).ToList();
        var sightings = Enumerable.Range(0, 60)
            .Select(i => TestData.Sighting(TestData.View(people[random.Next(6)], random, 1.3f), i, random.Next(10, 25)))
            .ToList();

        var actual = new FaceClusterer().Cluster(sightings).Select(c => Key(c.Sightings, sightings)).Order();

        Assert.Equal(BruteForce(sightings, 0.35f).Select(c => Key(c, sightings)).Order(), actual);
    }

    [Fact]
    public void Clusterer_NeverMergesFacesSeenInTheSameFrame()
    {
        // Twins: identical vectors, but on screen together in frame 5, and one appears alone in frame 9.
        var random = new Random(2);
        var identity = TestData.Identity(random);
        var left = TestData.Sighting(identity, 5);
        var right = TestData.Sighting(identity, 5, quality: 19);
        var alone = TestData.Sighting(identity, 9);

        var clusters = new FaceClusterer().Cluster([left, right, alone]);

        Assert.Equal(2, clusters.Count);
        Assert.DoesNotContain(clusters, c => c.Sightings.Contains(left) && c.Sightings.Contains(right));
    }

    [Fact]
    public void Clusterer_AcceptsNothing() => Assert.Empty(new FaceClusterer().Cluster([]));

    [Fact]
    public void Suppression_KeepsBestOfOverlappingBoxes()
    {
        FaceCandidate At(float left, float score) => new(new FaceBox(left, 0, left + 100, 100), score, new float[10]);

        var kept = ScrfdDetector.Suppress([At(0, 0.6f), At(10, 0.9f), At(300, 0.7f)], 0.4f);

        Assert.Equal([0.9f, 0.7f], kept.Select(k => k.Score));
    }

    private static string Key(IEnumerable<FaceSighting> cluster, List<FaceSighting> all)
        => string.Join(',', cluster.Select(t => all.IndexOf(t)).Order());

    private static List<List<FaceSighting>> BruteForce(List<FaceSighting> sightings, float threshold)
    {
        var clusters = sightings.Select(t => new List<FaceSighting> { t }).ToList();
        while (true)
        {
            var (best, left, right) = (threshold, -1, -1);
            for (var i = 0; i < clusters.Count; i++)
            {
                for (var j = i + 1; j < clusters.Count; j++)
                {
                    float total = 0, weight = 0;
                    foreach (var a in clusters[i])
                    {
                        foreach (var b in clusters[j])
                        {
                            var w = a.Face.Quality * b.Face.Quality;
                            total += w * VectorMath.Dot(a.Face.Embedding, b.Face.Embedding);
                            weight += w;
                        }
                    }

                    if (total / weight > best)
                    {
                        (best, left, right) = (total / weight, i, j);
                    }
                }
            }

            if (left < 0)
            {
                return clusters;
            }

            clusters[left].AddRange(clusters[right]);
            clusters.RemoveAt(right);
        }
    }
}
