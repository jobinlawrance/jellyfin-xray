using XRay.Core.Media;
using XRay.Core.Models;

namespace XRay.Core.Voice;

/// <summary>Who a voice was matched to, and how sure that is.</summary>
/// <param name="PersonId">The <see cref="XRayPerson.Id"/>, or null if the faces don't say.</param>
/// <param name="Share">Fraction of the voice's speech with that person's face on screen.</param>
/// <param name="Lift">How much more often their face is on screen while this voice speaks than during speech in general.</param>
/// <param name="RunnerUp">The next best person's share.</param>
/// <param name="Unseen">Seconds this voice speaks while that person's face is not on screen: what voice adds.</param>
public sealed record VoiceMatch(VoiceCluster Cluster, int? PersonId, double Share, double Lift, double RunnerUp, double Unseen);

/// <summary>Names voices after the faces on screen while they speak. Only this title's cast can be named.</summary>
public sealed class VoiceLabeller
{
    /// <summary>Faces with less confidence than this are not trusted to name a voice.</summary>
    public double MinFaceConfidence { get; init; } = 0.5;

    public double MinShare { get; init; } = 0.35;

    public double MinLift { get; init; } = 1.5;

    /// <summary>How far ahead of the next person the best one must be.</summary>
    public double MinMargin { get; init; } = 1.25;

    /// <summary>Voices heard for less than this many seconds are left unnamed.</summary>
    public double MinSpeakingTime { get; init; } = 4;

    public IReadOnlyList<VoiceMatch> Label(IReadOnlyList<VoiceCluster> voices, XRayDocument faces)
    {
        var onScreen = faces.Clusters
            .Where(c => c.IsShown(MinFaceConfidence))
            .GroupBy(c => c.PersonId!.Value)
            .ToDictionary(g => g.Key, g => TimeRange.Merge(g.SelectMany(c => c.Appearances), 1e-6));
        var allSpeech = TimeRange.Merge(voices.SelectMany(v => v.Speech));
        var totalSpeech = allSpeech.Sum(r => r.Duration);
        var baseline = onScreen.ToDictionary(p => p.Key, p => Overlap(allSpeech, p.Value) / Math.Max(totalSpeech, 1e-9));

        var matches = new List<VoiceMatch>();
        foreach (var voice in voices)
        {
            var shares = onScreen
                .Select(p => (Person: p.Key, Share: Overlap(voice.Speech, p.Value) / voice.SpeakingTime))
                .OrderByDescending(p => p.Share)
                .ToList();
            if (shares.Count == 0)
            {
                matches.Add(new VoiceMatch(voice, null, 0, 0, 0, voice.SpeakingTime));
                continue;
            }

            var (person, share) = shares[0];
            var runnerUp = shares.Count > 1 ? shares[1].Share : 0;
            var lift = baseline[person] > 0 ? share / baseline[person] : 0;
            var named = voice.SpeakingTime >= MinSpeakingTime && share >= MinShare && lift >= MinLift && share >= runnerUp * MinMargin;
            var unseen = voice.SpeakingTime - Overlap(voice.Speech, onScreen[person]);
            matches.Add(new VoiceMatch(voice, named ? person : null, share, lift, runnerUp, unseen));
        }

        return matches;
    }

    /// <summary>Seconds that two sorted lists of separate ranges have in common.</summary>
    public static double Overlap(IReadOnlyList<TimeRange> left, IReadOnlyList<TimeRange> right)
    {
        double total = 0;
        for (int i = 0, j = 0; i < left.Count && j < right.Count;)
        {
            var (a, b) = (left[i], right[j]);
            total += Math.Max(0, Math.Min(a.End, b.End) - Math.Max(a.Start, b.Start));
            if (a.End < b.End)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return total;
    }
}
