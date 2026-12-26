using XRay.Core.Clustering;
using XRay.Core.Labelling;

namespace XRay.Core.Tests;

public class LabellingTests
{
    [Fact]
    public void Hungarian_MatchesBruteForce()
    {
        var random = new Random(5);
        for (var round = 0; round < 200; round++)
        {
            var scores = new double[random.Next(1, 6), random.Next(1, 6)];
            for (var r = 0; r < scores.GetLength(0); r++)
            {
                for (var c = 0; c < scores.GetLength(1); c++)
                {
                    scores[r, c] = Math.Max(0, random.NextDouble() - 0.3);
                }
            }

            var assignment = HungarianAssignment.Maximize(scores);

            var used = assignment.Where(c => c >= 0).ToList();
            Assert.Equal(used.Count, used.Distinct().Count());
            Assert.Equal(Best(scores, 0, 0), assignment.Select((c, r) => c < 0 ? 0 : scores[r, c]).Sum(), 9);
        }
    }

    [Fact]
    public void Labeller_NamesClustersAndLeavesStrangersUnnamed()
    {
        var random = new Random(6);
        var people = Enumerable.Range(0, 4).Select(_ => TestData.Identity(random)).ToList();
        var stranger = TestData.Identity(random);
        var clusters = new List<FaceCluster>
        {
            Cluster(TestData.View(people[2], random), 0, 1, 2),
            Cluster(TestData.View(people[0], random), 3, 4),
            Cluster(stranger, 5, 6)
        };

        var labels = new CastLabeller().Label(clusters, Cast(people));

        Assert.Equal(2, labels[0]?.CastIndex);
        Assert.Equal(0, labels[1]?.CastIndex);
        Assert.Null(labels[2]);
        Assert.True(labels[0]!.Value.Confidence > 0.8);
    }

    [Fact]
    public void Labeller_GivesSplitClustersTheSamePerson_UnlessSeenTogether()
    {
        var random = new Random(8);
        var people = new[] { TestData.Identity(random), TestData.Identity(random) };
        var main = Cluster(people[0], 0, 1, 2);
        var split = Cluster(TestData.View(people[0], random), 7);
        var lookalike = Cluster(TestData.View(people[0], random), 1);

        var labels = new CastLabeller().Label([main, split, lookalike], Cast(people));

        Assert.Equal(0, labels[0]?.CastIndex);
        Assert.Equal(0, labels[1]?.CastIndex);
        Assert.Null(labels[2]);
    }

    [Fact]
    public void Labeller_NamesBothTwinsPlayedByOnePerson()
    {
        // Two groups of clear pictures of one person are nearly identical, even though they share frames.
        var random = new Random(12);
        var people = new[] { TestData.Identity(random), TestData.Identity(random) };
        var portraits = people.Select(p => TestData.View(p, random, 1.5f));
        var clusters = new List<FaceCluster>
        {
            Cluster(TestData.View(people[0], random, 0.2f), 0, 1, 2, 3),
            Cluster(TestData.View(people[0], random, 0.2f), 2, 3, 4),
            Cluster(TestData.View(people[1], random, 0.2f), 3, 4)
        };

        var labels = new CastLabeller().Label(clusters, Cast(portraits));

        Assert.Equal([0, 0, 1], labels.Select(l => l?.CastIndex));
    }

    [Fact]
    public void Labeller_NamesATwinAndAnUnclearFragmentSeenTogether()
    {
        // The fragment is of the same person but unlike both twins, and shares a frame with the second. Whichever
        // comes first, it must not cost the other its name.
        var random = new Random(13);
        var person = TestData.Identity(random);
        var main = Cluster(person, 0, 1, 2, 3);
        var twin = Cluster(TestData.View(person, random, 0.2f), 3, 7);
        var fragment = Cluster(TestData.View(person, random, 1.5f), 7);

        Assert.Equal([0, 0, 0], new CastLabeller().Label([main, twin, fragment], Cast([person])).Select(l => l?.CastIndex));
        Assert.Equal([0, 0, 0], new CastLabeller().Label([main, fragment, twin], Cast([person])).Select(l => l?.CastIndex));
    }

    [Fact]
    public void Labeller_AdoptsProfilesThatResembleANamedPerson_ButNotAStrangers()
    {
        // The portrait matches only the frontal view; the profile matches only the frontal view.
        var random = new Random(10);
        var (frontal, stranger) = (TestData.Identity(random), TestData.Identity(random));
        var portrait = TestData.View(frontal, random, 1.5f);
        var clusters = new List<FaceCluster>
        {
            Cluster(frontal, 0, 1, 2, 3),
            Cluster(stranger, 4, 5, 6),
            Cluster(TestData.View(frontal, random, 2), 7, 8),
            Cluster(TestData.View(stranger, random, 2), 9)
        };

        var labels = new CastLabeller { MinExtraSimilarity = 0.9 }.Label(clusters, Cast([portrait]));

        Assert.Equal([0, null, 0, null], labels.Select(l => l?.CastIndex));
    }

    [Fact]
    public void Labeller_HandlesEmptyCast()
        => Assert.Equal([null], new CastLabeller().Label([Cluster(TestData.Identity(new Random(9)), 0)], []));

    [Fact]
    public void Confidence_NeedsBothStrengthAndMargin()
    {
        Assert.Equal(1, CastLabeller.Confidence(0.6, 0.4), 3);
        Assert.True(CastLabeller.Confidence(0.6, 0) <= 0.5);
        Assert.True(CastLabeller.Confidence(0.2, 0.4) < 0.2);
    }

    private static FaceCluster Cluster(float[] identity, params int[] frames)
        => new(frames.Select(f => TestData.Sighting(identity, f)).ToList());

    private static List<CastReference> Cast(IEnumerable<float[]> people)
        => people.Select((p, i) => new CastReference(i, [p])).ToList();

    private static double Best(double[,] scores, int row, int usedColumns)
    {
        if (row == scores.GetLength(0))
        {
            return 0;
        }

        var best = Best(scores, row + 1, usedColumns);
        for (var c = 0; c < scores.GetLength(1); c++)
        {
            if ((usedColumns & (1 << c)) == 0)
            {
                best = Math.Max(best, scores[row, c] + Best(scores, row + 1, usedColumns | (1 << c)));
            }
        }

        return best;
    }
}
