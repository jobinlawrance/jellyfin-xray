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

    [Fact]
    public void WithoutCutsOutTakenTime()
    {
        var left = VoiceMatcher.Without([new TimeRange(0, 10), new TimeRange(20, 30)], [new TimeRange(5, 22)]);
        Assert.Equal([new TimeRange(0, 5), new TimeRange(22, 30)], left);
    }

    [Fact]
    public void CentringRemovesWhatAllVoicesShare()
    {
        var shared = Unit(0, 0, 0, 1);
        var samples = new[] { Mix(Alice, shared), Mix(Bob, shared) }
            .Select((e, i) => new VoiceSample(new TimeRange(i, i + 1), e)).ToList();

        var centred = VoiceAnalyzer.Centre(samples);

        Assert.True(VectorMath.Dot(samples[0].Embedding, samples[1].Embedding) > 0.5);
        Assert.True(VectorMath.Dot(centred[0].Embedding, centred[1].Embedding) < 0);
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

    private static float[] Mix(float[] a, float[] b)
    {
        var mixed = a.Zip(b, (x, y) => x + (2 * y)).ToArray();
        VectorMath.Normalize(mixed);
        return mixed;
    }

    private static float[] Unit(params float[] values)
    {
        VectorMath.Normalize(values);
        return values;
    }

    private static XRayCluster Cluster(int id, int? person, double confidence, params (double Start, double End)[] seen)
        => new(id, person, confidence, 0.6, [], seen.Select(s => new TimeRange(s.Start, s.End)).ToList());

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
