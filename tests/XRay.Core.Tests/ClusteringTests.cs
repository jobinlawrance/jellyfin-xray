using XRay.Core.Clustering;
using XRay.Core.Faces;

namespace XRay.Core.Tests;

public class ClusteringTests
{
    [Fact]
    public void Clusterer_RecoversIdentitiesFromNoisyTracks()
    {
        var random = new Random(1);
        var people = Enumerable.Range(0, 12).Select(_ => TestData.Identity(random)).ToList();
        var owner = new Dictionary<FaceTrack, int>();
        for (var i = 0; i < 300; i++)
        {
            owner.Add(TestData.Track(TestData.View(people[i % 12], random), i), i % 12);
        }

        var clusters = new TrackClusterer().Cluster([.. owner.Keys]);

        Assert.Equal(12, clusters.Count);
        Assert.All(clusters, cluster => Assert.Single(cluster.Tracks.Select(t => owner[t]).Distinct()));
        Assert.Equal(300, clusters.Sum(c => c.Tracks.Count));
    }

    [Fact]
    public void Clusterer_MatchesBruteForceMerging()
    {
        var random = new Random(7);
        var people = Enumerable.Range(0, 6).Select(_ => TestData.Identity(random)).ToList();
        var tracks = Enumerable.Range(0, 60)
            .Select(i => TestData.Track(TestData.View(people[random.Next(6)], random, 1.3f), i, random.Next(10, 25)))
            .ToList();

        var actual = new TrackClusterer().Cluster(tracks).Select(c => Key(c.Tracks, tracks)).Order();

        Assert.Equal(BruteForce(tracks, 0.35f).Select(c => Key(c, tracks)).Order(), actual);
    }

    [Fact]
    public void Clusterer_NeverMergesFacesSeenInTheSameFrame()
    {
        // Twins: identical vectors, but on screen together in frame 5, and one appears alone in frame 9.
        var random = new Random(2);
        var identity = TestData.Identity(random);
        var left = TestData.Track(identity, 5);
        var right = TestData.Track(identity, 5);
        var alone = TestData.Track(identity, 9);

        var clusters = new TrackClusterer().Cluster([left, right, alone]);

        Assert.Equal(2, clusters.Count);
        Assert.DoesNotContain(clusters, c => c.Tracks.Contains(left) && c.Tracks.Contains(right));
    }

    [Fact]
    public void Clusterer_AcceptsNoTracks() => Assert.Empty(new TrackClusterer().Cluster([]));

    [Fact]
    public void Tracker_FollowsPeopleWhoSwapPlaces()
    {
        var random = new Random(3);
        var (a, b) = (TestData.Identity(random), TestData.Identity(random));
        var tracker = new FaceTracker();
        tracker.Add(TestData.Point(0, 0), [TestData.Face(a, 0), TestData.Face(b, 500)]);
        tracker.Add(TestData.Point(1, 0), [TestData.Face(b, 0), TestData.Face(a, 500)]);

        var tracks = tracker.Complete();

        Assert.Equal(2, tracks.Count);
        Assert.All(tracks, t => Assert.Equal(t.Sightings[0].Face.Embedding, t.Sightings[1].Face.Embedding));
    }

    [Fact]
    public void Tracker_StartsAfreshInEachShot()
    {
        var identity = TestData.Identity(new Random(4));
        var tracker = new FaceTracker();
        tracker.Add(TestData.Point(0, 0), [TestData.Face(identity)]);
        tracker.Add(TestData.Point(1, 1), [TestData.Face(identity)]);

        Assert.Equal(2, tracker.Complete().Count);
    }

    [Fact]
    public void Suppression_KeepsBestOfOverlappingBoxes()
    {
        FaceCandidate At(float left, float score) => new(new FaceBox(left, 0, left + 100, 100), score, new float[10]);

        var kept = ScrfdDetector.Suppress([At(0, 0.6f), At(10, 0.9f), At(300, 0.7f)], 0.4f);

        Assert.Equal([0.9f, 0.7f], kept.Select(k => k.Score));
    }

    private static string Key(IEnumerable<FaceTrack> cluster, List<FaceTrack> all)
        => string.Join(',', cluster.Select(t => all.IndexOf(t)).Order());

    private static List<List<FaceTrack>> BruteForce(List<FaceTrack> tracks, float threshold)
    {
        var clusters = tracks.Select(t => new List<FaceTrack> { t }).ToList();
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
                            var w = a.Best.Face.Quality * b.Best.Face.Quality;
                            total += w * VectorMath.Dot(a.Embedding, b.Embedding);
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
