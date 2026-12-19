using XRay.Core.Models;

namespace XRay.Core.Labelling;

/// <summary>Somebody's decision on who a face is, kept apart from the result so that it outlives it.</summary>
/// <param name="Signature">The face, as <see cref="FaceSignature"/> gives it.</param>
/// <param name="Person">Who it is, or null for somebody not in the cast.</param>
public sealed record FaceFix(byte[] Signature, XRayPerson? Person);

/// <summary>
/// Repeats earlier fixes in a new result for the same title, such as after its file was replaced. Goes by faces, as
/// the new file may have another cut, speed or audio language.
/// </summary>
public static class FixCarrier
{
    /// <summary>Less alike than this may be somebody else.</summary>
    public const double MinSimilarity = 0.7;

    /// <summary>Applies each fix to the group of faces most like it.</summary>
    /// <returns>The new result, and for each fix the group it went to or null if none was like enough.</returns>
    public static (XRayDocument Document, IReadOnlyList<XRayCluster?> Placed) Carry(XRayDocument document, IReadOnlyList<FaceFix> fixes)
    {
        var placed = new XRayCluster?[fixes.Count];
        var pairs = fixes
            .SelectMany((fix, i) => document.Clusters
                .Where(c => c.Signature is not null)
                .Select(c => (Fix: i, Cluster: c, Similarity: FaceSignature.Similarity(fix.Signature, c.Signature!))))
            .Where(pair => pair.Similarity >= MinSimilarity)
            .OrderByDescending(pair => pair.Similarity);
        var taken = new HashSet<int>();
        foreach (var (index, cluster, _) in pairs)
        {
            if (placed[index] is not null || taken.Contains(cluster.Id))
            {
                continue;
            }

            // The cast may have been edited since, which changes people's numbers.
            var person = fixes[index].Person is { } wanted ? document.People.FirstOrDefault(p => IsSame(p, wanted)) : null;
            if (person is null && fixes[index].Person is not null)
            {
                continue;
            }

            document = document.WithCorrection(cluster.Id, person?.Id);
            placed[index] = cluster;
            taken.Add(cluster.Id);
        }

        return (document, placed);
    }

    private static bool IsSame(XRayPerson left, XRayPerson right)
        => left.TmdbId is not null && right.TmdbId is not null ? left.TmdbId == right.TmdbId : left.Name == right.Name;
}
