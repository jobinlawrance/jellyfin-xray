using XRay.Core.Labelling;
using XRay.Core.Media;
using XRay.Core.Models;

namespace XRay.Core.Voice;

/// <summary>One person's voice, learned from moments when only their face was on screen.</summary>
/// <param name="Seeds">Samples heard while they were the only named face on screen.</param>
internal sealed record LearnedVoice(int PersonId, float[] Embedding, int Seeds);

/// <summary>
/// Names voices from the faces: each named person's voice is learned from the samples heard while theirs is the only
/// face on screen, then every sample is matched against those voices. Charade: 72% of the speech named. Spider-Man:
/// Brand New Day, checked against the closed captions that name who speaks: 67% of the named speech in captioned lines
/// right, and those lines are the hard ones (people off screen or masked). Agreement between the two halves of a film
/// (99-100% on Charade) proved a poor guide to that. Clustering voices first split one voice into many groups or merged
/// several.
/// </summary>
public sealed class VoiceMatcher
{
    /// <summary>Faces less certain than this don't teach anyone's voice.</summary>
    public double MinFaceConfidence { get; init; } = 0.5;

    /// <summary>Fewest seed samples to learn a voice from.</summary>
    public int MinSeeds { get; init; } = 6;

    /// <summary>Fraction of seeds kept after each round of dropping the least alike.</summary>
    public double KeepFraction { get; init; } = 0.6;

    public int Rounds { get; init; } = 3;

    /// <summary>Similarity to a learned voice needed to name a sample.</summary>
    public float MinSimilarity { get; init; } = 0.45f;

    /// <summary>How far ahead of the next voice the best one must be.</summary>
    public float MinMargin { get; init; } = 0.08f;

    /// <summary>Samples of one voice this close together form one segment, in seconds.</summary>
    public double MaxGap { get; init; } = 0.5;

    /// <summary>An unrecognised face needs one person's voice for this long while it is seen, in seconds.</summary>
    public double MinFaceSpeech { get; init; } = 4;

    /// <summary>And that voice must be this share of the speech heard while the face is seen.</summary>
    public double MinFaceShare { get; init; } = 0.6;

    /// <summary>
    /// And the face must look most like that same person, at least this much. On Charade every face named by voice
    /// alone that failed this was wrong: people listening while someone off screen spoke, or a photograph.
    /// </summary>
    public double MinFaceLikeness { get; init; } = 0.3;

    /// <summary>A costume is seen at least this long, in seconds, so a one-off shot can't be named.</summary>
    public double MinCostumeTime { get; init; } = 20;

    /// <summary>Its wearer's voice leads in at least this many scenes it is seen in.</summary>
    public int MinCostumeScenes { get; init; } = 3;

    /// <summary>
    /// And in this many times as many scenes as anyone else's whose part names two identities. Others are not counted:
    /// they are mostly whoever talks to the costume (in Spider-Man, Zendaya's voice led 3 of the mask's scenes).
    /// </summary>
    public double MinCostumeLead { get; init; } = 2;

    /// <summary>
    /// The costume is on screen with its wearer's own face for at most this share of its time. Spider-Man's mask:
    /// never. A group of blurred background faces Tom Holland talked over: 22%.
    /// </summary>
    public double MaxCostumeWithWearer { get; init; } = 0.1;

    /// <summary>A scene counts when at least this much speech, in seconds, is heard with the costume in it.</summary>
    public double MinCostumeSceneSpeech { get; init; } = 1;

    public XRayVoices Match(IReadOnlyList<VoiceSample> samples, XRayDocument faces, int audioTrack, string? language, double speechSeconds)
    {
        var people = faces.Clusters
            .Where(c => c.IsShown(MinFaceConfidence))
            .GroupBy(c => c.PersonId!.Value)
            .ToDictionary(g => g.Key, g => TimeRange.Merge(g.SelectMany(c => c.Appearances), 1e-6));
        var voices = Learn(samples, OnScreen(samples, people), FacesOnScreen(samples, faces));
        var segments = Segments(samples, voices);
        return new XRayVoices(
            audioTrack,
            language,
            Math.Round(speechSeconds, 1),
            Math.Round(segments.Where(s => s.PersonId is not null).Sum(s => s.End - s.Start), 1),
            segments,
            voices.Select(v => new XRayVoice(v.PersonId, v.Seeds, FaceSignature.Of(v.Embedding))).ToList(),
            FacesByVoice(faces, segments, people),
            Improvements.Current);
    }

    /// <summary>Seconds that two sorted lists of separate ranges have in common.</summary>
    internal static double Overlap(IReadOnlyList<TimeRange> left, IReadOnlyList<TimeRange> right)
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

    /// <summary>Who is on screen during each sample: named people whose face covers at least half of it.</summary>
    internal static IReadOnlyList<IReadOnlyList<int>> OnScreen(IReadOnlyList<VoiceSample> samples, IReadOnlyDictionary<int, IReadOnlyList<TimeRange>> people)
        => samples
            .Select(s => (IReadOnlyList<int>)people
                .Where(p => Overlap([s.Time], p.Value) >= s.Time.Duration / 2)
                .Select(p => p.Key)
                .ToList())
            .ToList();

    /// <summary>How many faces, named or not, cover at least half of each sample.</summary>
    internal static IReadOnlyList<int> FacesOnScreen(IReadOnlyList<VoiceSample> samples, XRayDocument faces)
    {
        var counts = new int[samples.Count];
        var order = Enumerable.Range(0, samples.Count).OrderBy(i => samples[i].Time.Start).ToArray();
        var starts = order.Select(i => samples[i].Time.Start).ToArray();
        foreach (var cluster in faces.Clusters)
        {
            foreach (var seen in TimeRange.Merge(cluster.Appearances, 1e-6))
            {
                // Samples are short, so only those starting near this appearance can overlap it by half.
                var first = Array.BinarySearch(starts, seen.Start - 5);
                for (var k = first < 0 ? ~first : first; k < order.Length && samples[order[k]].Time.Start < seen.End; k++)
                {
                    var time = samples[order[k]].Time;
                    if (Math.Min(time.End, seen.End) - Math.Max(time.Start, seen.Start) >= time.Duration / 2)
                    {
                        counts[order[k]]++;
                    }
                }
            }
        }

        return counts;
    }

    /// <param name="faces">How many faces, named or not, are on screen during each sample.</param>
    internal IReadOnlyList<LearnedVoice> Learn(IReadOnlyList<VoiceSample> samples, IReadOnlyList<IReadOnlyList<int>> onScreen, IReadOnlyList<int> faces)
    {
        var voices = new List<LearnedVoice>();

        // Only while nobody else at all is seen: with an unrecognised face beside them, the voice was often that
        // face's. In Spider-Man that cut wrong names for a voice-only role from 66% of its lines to 10%.
        var seedsByPerson = samples
            .Select((sample, i) => (Sample: sample, Visible: onScreen[i], Faces: faces[i]))
            .Where(x => x.Visible.Count == 1 && x.Faces <= 1)
            .GroupBy(x => x.Visible[0], x => x.Sample);
        foreach (var group in seedsByPerson.OrderBy(g => g.Key))
        {
            var seeds = group.ToList();
            if (seeds.Count < MinSeeds)
            {
                continue;
            }

            // The person on screen is often listening, not speaking. Their own voice is the one most seeds share, so
            // drop the samples least like the average, a few times over.
            var kept = seeds;
            var embedding = Average(kept);
            for (var round = 0; round < Rounds; round++)
            {
                var centre = embedding;
                kept = kept.OrderByDescending(s => VectorMath.Dot(s.Embedding, centre))
                    .Take(Math.Max(MinSeeds / 2, (int)(kept.Count * KeepFraction)))
                    .ToList();
                embedding = Average(kept);
            }

            voices.Add(new LearnedVoice(group.Key, embedding, seeds.Count));
        }

        return voices;
    }

    /// <summary>Names each sample after the most alike voice, if clearly so, and joins neighbours of one voice.</summary>
    internal IReadOnlyList<XRayVoiceSegment> Segments(IReadOnlyList<VoiceSample> samples, IReadOnlyList<LearnedVoice> voices)
    {
        var segments = new List<XRayVoiceSegment>();
        var (sum, count) = (0.0, 0);
        foreach (var sample in samples.OrderBy(s => s.Time.Start))
        {
            var ranked = voices.Select(v => (v.PersonId, Similarity: VectorMath.Dot(sample.Embedding, v.Embedding)))
                .OrderByDescending(x => x.Similarity)
                .ToList();
            int? person = null;
            var similarity = 0.0;
            if (ranked.Count > 0)
            {
                var margin = ranked[0].Similarity - (ranked.Count > 1 ? ranked[1].Similarity : 0);
                similarity = ranked[0].Similarity;
                person = similarity >= MinSimilarity && margin >= MinMargin ? ranked[0].PersonId : null;
            }

            if (segments.Count > 0 && segments[^1].PersonId == person && sample.Time.Start - segments[^1].End <= MaxGap)
            {
                (sum, count) = (sum + similarity, count + 1);
                segments[^1] = segments[^1] with { End = Math.Max(segments[^1].End, sample.Time.End), Similarity = Math.Round(sum / count, 3) };
            }
            else
            {
                (sum, count) = (similarity, 1);
                segments.Add(new XRayVoiceSegment(sample.Time.Start, sample.Time.End, person, Math.Round(similarity, 3)));
            }
        }

        return segments;
    }

    /// <summary>
    /// Names faces too unclear to recognise when one person's voice is heard whenever they are seen, that person's own
    /// face is not on screen at the time, and the face looks more like them than like anyone else.
    /// </summary>
    internal IReadOnlyList<XRayFaceByVoice> FacesByVoice(XRayDocument faces, IReadOnlyList<XRayVoiceSegment> segments, IReadOnlyDictionary<int, IReadOnlyList<TimeRange>> people)
    {
        var looks = faces.Clusters
            .Where(c => c.IsShown(MinFaceConfidence) && c.Signature is not null)
            .Select(c => (Person: c.PersonId!.Value, Face: FaceSignature.ToVector(c.Signature!)))
            .ToList();
        var speech = TimeRange.Merge(segments.Select(s => new TimeRange(s.Start, s.End)), 1e-6);
        var byPerson = segments.Where(s => s.PersonId is not null)
            .GroupBy(s => s.PersonId!.Value)
            .ToDictionary(g => g.Key, g => TimeRange.Merge(g.Select(s => new TimeRange(s.Start, s.End)), 1e-6));
        var named = new List<XRayFaceByVoice>();
        foreach (var cluster in faces.Clusters.Where(c => !c.IsShown(MinFaceConfidence) && !c.Corrected && c.Signature is not null))
        {
            if (looks.Count == 0)
            {
                break;
            }

            var face = FaceSignature.ToVector(cluster.Signature!);
            var likest = looks.Select(l => (l.Person, Likeness: VectorMath.Dot(face, l.Face)))
                .OrderByDescending(l => l.Likeness)
                .First();
            var seen = TimeRange.Merge(cluster.Appearances, 1e-6);
            var heard = Overlap(seen, speech);
            if (heard < MinFaceSpeech)
            {
                continue;
            }

            var voices = byPerson
                .Select(p => (Person: p.Key, Time: Overlap(Without(seen, people.GetValueOrDefault(p.Key) ?? []), p.Value)))
                .OrderByDescending(x => x.Time)
                .ToList();
            if (voices.Count == 0)
            {
                continue;
            }

            var best = voices[0];
            if (likest.Likeness >= MinFaceLikeness)
            {
                // An unclear face: the voice confirms who it already looks most like.
                if (best.Person == likest.Person && best.Time >= MinFaceSpeech && best.Time / heard >= MinFaceShare)
                {
                    named.Add(new XRayFaceByVoice(cluster.Id, best.Person, Math.Round(best.Time / heard, 3)));
                }
            }
            else if (CostumeWearer(faces, seen, byPerson, people) is { } wearer)
            {
                var worn = voices.First(v => v.Person == wearer).Time;
                named.Add(new XRayFaceByVoice(cluster.Id, wearer, Math.Round(worn / heard, 3), Costume: true));
            }
        }

        return named;
    }

    /// <summary>
    /// Who wears a face that looks like nobody, if it is a costume. Only people whose part names two identities count:
    /// in Night of the Living Dead a newsreader on a television, watched by Barbra alone, would otherwise have been
    /// named after Judith O'Dea. Their voices are compared scene by scene, not in seconds over the title: with a mask
    /// on screen we often hear whoever is talking to it, and Spider-Man's own voice was recognised for only a few
    /// seconds a scene, so in seconds Tom Holland led Florence Pugh by 28 to 17, but in scenes by 7 to 2.
    /// </summary>
    private int? CostumeWearer(XRayDocument faces, IReadOnlyList<TimeRange> seen, IReadOnlyDictionary<int, IReadOnlyList<TimeRange>> byPerson, IReadOnlyDictionary<int, IReadOnlyList<TimeRange>> people)
    {
        if (seen.Sum(r => r.Duration) < MinCostumeTime)
        {
            return null;
        }

        var candidates = faces.People.Where(p => p.Role is { } role && HasTwoIdentities(role) && byPerson.ContainsKey(p.Id))
            .Select(p => p.Id)
            .ToList();
        var leads = new Dictionary<int, int>();
        foreach (var scene in faces.Scenes)
        {
            var inScene = seen.Select(r => new TimeRange(Math.Max(r.Start, scene.Start), Math.Min(r.End, scene.End)))
                .Where(r => r.End > r.Start)
                .ToList();
            if (inScene.Count == 0)
            {
                continue;
            }

            var heard = candidates
                .Select(p => (Person: p, Time: Overlap(Without(inScene, people.GetValueOrDefault(p) ?? []), byPerson[p])))
                .Where(x => x.Time >= MinCostumeSceneSpeech)
                .OrderByDescending(x => x.Time)
                .Take(2)
                .ToList();

            // A tie leads nowhere: the cast order must not decide it.
            if (heard.Count > 0 && (heard.Count == 1 || heard[0].Time > heard[1].Time))
            {
                leads[heard[0].Person] = leads.GetValueOrDefault(heard[0].Person) + 1;
            }
        }

        var ranked = leads.OrderByDescending(l => l.Value).ToList();
        if (ranked.Count == 0 || ranked[0].Value < MinCostumeScenes || (ranked.Count > 1 && ranked[0].Value < ranked[1].Value * MinCostumeLead))
        {
            return null;
        }

        var wearer = ranked[0].Key;
        var withWearer = Overlap(seen, people.GetValueOrDefault(wearer) ?? []);
        return withWearer <= seen.Sum(r => r.Duration) * MaxCostumeWithWearer ? wearer : null;
    }

    /// <summary>Parts such as "Peter Parker / Spider-Man" or "Frank Castle / Punisher", but not "Narrator (voice)".</summary>
    internal static bool HasTwoIdentities(string role)
    {
        var parts = role.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && !role.Contains("(voice)", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The parts of sorted ranges <paramref name="ranges"/> outside sorted ranges <paramref name="taken"/>.</summary>
    internal static List<TimeRange> Without(IReadOnlyList<TimeRange> ranges, IReadOnlyList<TimeRange> taken)
    {
        var result = new List<TimeRange>();
        foreach (var range in ranges)
        {
            var start = range.Start;
            foreach (var t in taken.Where(t => t.End > range.Start && t.Start < range.End))
            {
                if (t.Start > start)
                {
                    result.Add(new TimeRange(start, t.Start));
                }

                start = Math.Max(start, t.End);
            }

            if (start < range.End)
            {
                result.Add(new TimeRange(start, range.End));
            }
        }

        return result;
    }

    private static float[] Average(IReadOnlyList<VoiceSample> samples)
    {
        var sum = new float[samples[0].Embedding.Length];
        foreach (var sample in samples)
        {
            VectorMath.AddScaled(sum, sample.Embedding, 1);
        }

        VectorMath.Normalize(sum);
        return sum;
    }
}
