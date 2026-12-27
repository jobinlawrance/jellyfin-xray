using XRay.Core.Media;
using XRay.Core.Models;

namespace XRay.Core.Voice;

/// <summary>One person's voice, learned from moments when only their face was on screen.</summary>
/// <param name="Seeds">Samples heard while they were the only named face on screen.</param>
/// <param name="Kept">Of those, how many were kept as most alike: the rest were likely someone else speaking off screen.</param>
public sealed record LearnedVoice(int PersonId, float[] Embedding, int Seeds, int Kept);

/// <summary>A sample of speech and who it was matched to.</summary>
public sealed record VoiceAssignment(VoiceSample Sample, int? PersonId, float Similarity, float Margin);

/// <summary>
/// Learns each named person's voice from the samples heard while only their face is on screen, then matches every
/// sample against those voices. Avoids clustering, which splits one voice into many groups or merges several.
/// </summary>
public sealed class VoiceEnroller
{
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

    /// <summary>Who is on screen during each sample: named people whose face covers at least half of it.</summary>
    public IReadOnlyList<IReadOnlyList<int>> OnScreen(IReadOnlyList<VoiceSample> samples, XRayDocument faces)
    {
        var people = faces.Clusters
            .Where(c => c.IsShown(MinFaceConfidence))
            .GroupBy(c => c.PersonId!.Value)
            .Select(g => (Person: g.Key, Ranges: TimeRange.Merge(g.SelectMany(c => c.Appearances), 1e-6)))
            .ToList();
        return samples
            .Select(s => (IReadOnlyList<int>)people
                .Where(p => VoiceLabeller.Overlap([s.Time], p.Ranges) >= s.Time.Duration / 2)
                .Select(p => p.Person)
                .ToList())
            .ToList();
    }

    public IReadOnlyList<LearnedVoice> Learn(IReadOnlyList<VoiceSample> samples, IReadOnlyList<IReadOnlyList<int>> onScreen)
    {
        var voices = new List<LearnedVoice>();
        var seedsByPerson = samples
            .Select((sample, i) => (Sample: sample, Visible: onScreen[i]))
            .Where(x => x.Visible.Count == 1)
            .GroupBy(x => x.Visible[0], x => x.Sample);
        foreach (var group in seedsByPerson)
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

            voices.Add(new LearnedVoice(group.Key, embedding, seeds.Count, kept.Count));
        }

        return voices;
    }

    public IReadOnlyList<VoiceAssignment> Assign(IReadOnlyList<VoiceSample> samples, IReadOnlyList<LearnedVoice> voices)
    {
        return samples.Select(sample =>
        {
            var ranked = voices.Select(v => (v.PersonId, Similarity: VectorMath.Dot(sample.Embedding, v.Embedding)))
                .OrderByDescending(x => x.Similarity)
                .ToList();
            if (ranked.Count == 0)
            {
                return new VoiceAssignment(sample, null, 0, 0);
            }

            var margin = ranked[0].Similarity - (ranked.Count > 1 ? ranked[1].Similarity : 0);
            var named = ranked[0].Similarity >= MinSimilarity && margin >= MinMargin;
            return new VoiceAssignment(sample, named ? ranked[0].PersonId : null, ranked[0].Similarity, margin);
        }).ToList();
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
