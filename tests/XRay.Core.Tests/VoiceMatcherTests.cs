using XRay.Core.Labelling;
using XRay.Core.Media;
using XRay.Core.Models;
using XRay.Core.Voice;

namespace XRay.Core.Tests;

public sealed class VoiceMatcherTests
{
    // Three made-up voices, each mostly one direction with a little noise.
    private static readonly float[] Alice = Unit(1, 0, 0, 0);
    private static readonly float[] Bob = Unit(0, 1, 0, 0);
    private static readonly float[] Carol = Unit(0, 0, 1, 0);

    [Fact]
    public void LearnsVoicesFromSoloFacesAndNamesSpeechOffScreen()
    {
        // Alice on screen alone 0-20 s, Bob alone 30-50 s; between 60 and 70 nobody is seen but Alice talks.
        var faces = Document(
            Cluster(1, 0, 0.9, (0, 20)),
            Cluster(2, 1, 0.9, (30, 50)));
        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 50)).Concat(Speak(Alice, 60, 70)).ToList();

        var voices = new VoiceMatcher().Match(samples, faces, 1, "eng", 50);

        Assert.Equal([0, 1], voices.People.Select(p => p.PersonId));
        Assert.Equal(1, voices.AudioTrack);
        Assert.Contains(voices.Segments, s => s.PersonId == 0 && s.Start <= 60 && s.End >= 69);
        Assert.Contains(voices.Segments, s => s.PersonId == 1 && s.Start <= 30.5 && s.End >= 49);
        Assert.DoesNotContain(voices.Segments, s => s.PersonId == 1 && s.Start >= 55);
    }

    [Fact]
    public void LeavesUnknownVoicesUnnamed()
    {
        var faces = Document(Cluster(1, 0, 0.9, (0, 20)), Cluster(2, 1, 0.9, (30, 50)));
        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 50)).Concat(Speak(Carol, 60, 70)).ToList();

        var voices = new VoiceMatcher().Match(samples, faces, 0, null, 50);

        Assert.All(voices.Segments.Where(s => s.Start >= 60), s => Assert.Null(s.PersonId));
    }

    [Fact]
    public void NeedsEnoughSoloSpeechToLearnAVoice()
    {
        // Bob is seen alone for only 3 s: too little to learn from.
        var faces = Document(Cluster(1, 0, 0.9, (0, 20)), Cluster(2, 1, 0.9, (30, 33)));
        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 33)).ToList();

        var voices = new VoiceMatcher().Match(samples, faces, 0, null, 23);

        Assert.Equal([0], voices.People.Select(p => p.PersonId));
    }

    [Fact]
    public void NamesAnUnclearFaceByTheVoiceHeardWithIt()
    {
        // An unclear face (cluster 3, unnamed, a bit like Bob) is seen 60-80 s while Bob's voice is heard and Bob's face is not.
        var faces = Document(
            Cluster(1, 0, 0.9, (0, 20)) with { Signature = FaceSignature.Of(Unit(1, 0, 0, 0)) },
            Cluster(2, 1, 0.9, (30, 50)) with { Signature = FaceSignature.Of(Unit(0, 1, 0, 0)) },
            Cluster(3, null, 0, (60, 80)) with { Signature = FaceSignature.Of(Unit(0.3f, 1, 1, 0)) });
        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 50)).Concat(Speak(Bob, 60, 80)).ToList();

        var voices = new VoiceMatcher().Match(samples, faces, 0, null, 60);

        var face = Assert.Single(voices.Faces);
        Assert.Equal(3, face.ClusterId);
        Assert.Equal(1, face.PersonId);
        Assert.True(face.Share > 0.9);
    }

    [Fact]
    public void DoesNotNameAListenerAfterTheVoiceTheyHear()
    {
        // Cluster 3 looks like Alice but is seen while Bob talks off screen: a reaction shot.
        var faces = Document(
            Cluster(1, 0, 0.9, (0, 20)) with { Signature = FaceSignature.Of(Unit(1, 0, 0, 0)) },
            Cluster(2, 1, 0.9, (30, 50)) with { Signature = FaceSignature.Of(Unit(0, 1, 0, 0)) },
            Cluster(3, null, 0, (60, 80)) with { Signature = FaceSignature.Of(Unit(1, 0.3f, 1, 0)) });
        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 50)).Concat(Speak(Bob, 60, 80)).ToList();

        Assert.Empty(new VoiceMatcher().Match(samples, faces, 0, null, 60).Faces);
    }

    [Fact]
    public void DoesNotNameAFaceSeenWhileTheOwnerOfTheVoiceIsAlsoOnScreen()
    {
        // Cluster 3 stands next to Bob while Bob talks: the voice is Bob's own face's, not the stranger's.
        var faces = Document(
            Cluster(1, 0, 0.9, (0, 20)),
            Cluster(2, 1, 0.9, (30, 50), (60, 80)),
            Cluster(3, null, 0, (60, 80)));
        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 50)).Concat(Speak(Bob, 60, 80)).ToList();

        Assert.Empty(new VoiceMatcher().Match(samples, faces, 0, null, 60).Faces);
    }

    [Theory]
    [InlineData("Peter Parker / Spider-Man", true)]
    [InlineData("Barbra", false)]
    public void NamesACostumeAfterTheVoiceOfAWearerWithTwoIdentities(string role, bool named)
    {
        // A mask (cluster 3, like nobody) is seen in three scenes while Bob talks and Bob's face is not seen.
        var faces = Costumed(role, "Alice", (100, 120), (160, 180), (220, 240));
        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 50))
            .Concat(Speak(Bob, 100, 120)).Concat(Speak(Bob, 160, 180)).Concat(Speak(Bob, 220, 240)).ToList();

        var voices = new VoiceMatcher().Match(samples, faces, 0, null, 100);

        Assert.Equal(named, voices.Faces.Any(f => f is { ClusterId: 3, PersonId: 1, Costume: true }));
    }

    [Fact]
    public void DoesNotNameACostumeWhoseWearerLeadsInFewerThanThreeScenes()
    {
        var faces = Costumed("Peter Parker / Spider-Man", "Alice", (100, 140), (160, 200));
        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 50)).Concat(Speak(Bob, 100, 140)).Concat(Speak(Bob, 160, 200)).ToList();

        Assert.Empty(new VoiceMatcher().Match(samples, faces, 0, null, 120).Faces);
    }

    [Fact]
    public void CountsScenesNotSecondsAndIgnoresPartsWithOneIdentity()
    {
        // Bob leads three scenes by a little; Alice (also two identities) talks longer, but in one scene; Carol's part
        // has one identity, and she outtalks Bob in two of his scenes.
        var faces = Costumed("Peter Parker / Spider-Man", "Natasha Romanoff / Black Widow", (100, 120), (160, 180), (220, 240), (250, 280));
        faces = faces with
        {
            People = [.. faces.People, new XRayPerson(2, "Carol", "MJ", null, null)],
            Clusters = [.. faces.Clusters, Cluster(4, 2, 0.9, (290, 299))],
            Scenes = [new(0, 60), new(60, 155), new(155, 215), new(215, 245), new(245, 289), new(289, 300)]
        };
        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 50)).Concat(Speak(Carol, 290, 299))
            .Concat(Speak(Bob, 100, 106)).Concat(Speak(Carol, 106, 120))
            .Concat(Speak(Bob, 160, 166)).Concat(Speak(Carol, 166, 180))
            .Concat(Speak(Bob, 220, 230)).Concat(Speak(Alice, 250, 280)).ToList();

        var voices = new VoiceMatcher().Match(samples, faces, 0, null, 150);

        Assert.Contains(voices.Faces, f => f is { ClusterId: 3, PersonId: 1, Costume: true });
    }

    [Fact]
    public void DoesNotNameAsACostumeFacesOftenSeenBesideTheWearer()
    {
        // Bob's voice leads in all four scenes, but his own face is beside the "mask" for an eighth of its time:
        // background faces, not a costume.
        var faces = Costumed("Peter Parker / Spider-Man", "Alice", (100, 120), (160, 180), (220, 240), (260, 280));
        faces = faces with
        {
            Clusters = [.. faces.Clusters, Cluster(4, 1, 0.9, (100, 110))],
            Scenes = [new(0, 60), new(60, 155), new(155, 215), new(215, 250), new(250, 300)]
        };
        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 50)).Concat(Speak(Bob, 100, 120))
            .Concat(Speak(Bob, 160, 180)).Concat(Speak(Bob, 220, 240)).Concat(Speak(Bob, 260, 280)).ToList();

        Assert.DoesNotContain(new VoiceMatcher().Match(samples, faces, 0, null, 120).Faces, f => f.ClusterId == 3);
        Assert.Contains(
            new VoiceMatcher { MaxCostumeWithWearer = 0.2 }.Match(samples, faces, 0, null, 120).Faces,
            f => f is { ClusterId: 3, PersonId: 1, Costume: true });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DoesNotNameACostumeWhenTwoWearersTieInEveryScene(bool reversed)
    {
        // Bob and Alice, both with two identities, speak equally long in each of three scenes with the mask.
        var faces = Costumed("Peter Parker / Spider-Man", "Natasha Romanoff / Black Widow", (100, 120), (160, 180), (220, 240));
        if (reversed)
        {
            faces = faces with { People = [.. faces.People.Reverse()] };
        }

        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 50))
            .Concat(Speak(Bob, 100, 110)).Concat(Speak(Alice, 110, 120))
            .Concat(Speak(Bob, 160, 170)).Concat(Speak(Alice, 170, 180))
            .Concat(Speak(Bob, 220, 230)).Concat(Speak(Alice, 230, 240)).ToList();

        Assert.Empty(new VoiceMatcher().Match(samples, faces, 0, null, 100).Faces);
    }

    [Fact]
    public void DoesNotNameACostumeWhenTwoWearersLeadAsOften()
    {
        var faces = Costumed("Peter Parker / Spider-Man", "Natasha Romanoff / Black Widow", (100, 110), (120, 130), (160, 170), (180, 190), (220, 230), (240, 250));
        faces = faces with { Scenes = [new(0, 60), new(60, 115), new(115, 155), new(155, 175), new(175, 215), new(215, 235), new(235, 300)] };
        var samples = Speak(Alice, 0, 20).Concat(Speak(Bob, 30, 50))
            .Concat(Speak(Bob, 100, 110)).Concat(Speak(Alice, 120, 130))
            .Concat(Speak(Bob, 160, 170)).Concat(Speak(Alice, 180, 190))
            .Concat(Speak(Bob, 220, 230)).Concat(Speak(Alice, 240, 250)).ToList();

        Assert.Empty(new VoiceMatcher().Match(samples, faces, 0, null, 120).Faces);
    }

    [Theory]
    [InlineData("Peter Parker / Spider-Man", true)]
    [InlineData("Frank Castle/Punisher", true)]
    [InlineData("E.V. (voice)", false)]
    [InlineData("Narrator / Host (voice)", false)]
    [InlineData("MJ", false)]
    public void RecognisesPartsWithTwoIdentities(string role, bool expected)
        => Assert.Equal(expected, VoiceMatcher.HasTwoIdentities(role));

    [Fact]
    public void WithoutCutsOutTakenTime()
    {
        var left = VoiceMatcher.Without([new TimeRange(0, 10), new TimeRange(20, 30)], [new TimeRange(5, 22)]);
        Assert.Equal([new TimeRange(0, 5), new TimeRange(22, 30)], left);
    }

    [Fact]
    public void LearnsOnlyWhileNoOtherFaceIsSeen()
    {
        // Bob is seen alone only while an unrecognised face is beside him, whose voice (Carol's) is the one heard.
        var faces = Document(
            Cluster(1, 0, 0.9, (0, 20)),
            Cluster(2, 1, 0.9, (30, 50)),
            Cluster(3, null, 0, (30, 50)));
        var samples = Speak(Alice, 0, 20).Concat(Speak(Carol, 30, 50)).ToList();

        var voices = new VoiceMatcher().Match(samples, faces, 0, null, 40);

        Assert.Equal([0], voices.People.Select(p => p.PersonId));
    }

    private static IEnumerable<VoiceSample> Speak(float[] voice, double from, double to)
    {
        var random = new Random((int)from);
        for (var t = from; t + 1.5 <= to + 1e-9; t += 0.75)
        {
            var noisy = voice.Select(v => v + ((float)random.NextDouble() * 0.2f) - 0.1f).ToArray();
            VectorMath.Normalize(noisy);
            yield return new VoiceSample(new TimeRange(t, t + 1.5), noisy);
        }
    }

    private static float[] Unit(params float[] values)
    {
        VectorMath.Normalize(values);
        return values;
    }

    private static XRayCluster Cluster(int id, int? person, double confidence, params (double Start, double End)[] seen)
        => new(id, person, confidence, 0.6, [], seen.Select(s => new TimeRange(s.Start, s.End)).ToList());

    /// <summary>Alice seen 0-20 s, Bob 30-50 s, with the given parts, and a mask like neither of them.</summary>
    private static XRayDocument Costumed(string bobsRole, string alicesRole, params (double Start, double End)[] mask) => Document(
            Cluster(1, 0, 0.9, (0, 20)) with { Signature = FaceSignature.Of(Unit(1, 0, 0, 0)) },
            Cluster(2, 1, 0.9, (30, 50)) with { Signature = FaceSignature.Of(Unit(0, 1, 0, 0)) },
            Cluster(3, null, 0, mask) with { Signature = FaceSignature.Of(Unit(0, 0, 0, 1)) }) with
    {
        Duration = 300,
        People = [new XRayPerson(0, "Alice", alicesRole, null, null), new XRayPerson(1, "Bob", bobsRole, null, null)],
        Scenes = [new(0, 60), new(60, 155), new(155, 215), new(215, 300)]
    };

    private static XRayDocument Document(params XRayCluster[] clusters) => new()
    {
        GeneratedAt = default,
        Duration = 100,
        Media = new MediaFingerprint(1, default),
        People = [new XRayPerson(0, "Alice", null, null, null), new XRayPerson(1, "Bob", null, null, null)],
        Scenes = [new(0, 100)],
        Clusters = clusters
    };
}
