using XRay.Core.Models;

namespace XRay.Core.Labelling;

/// <summary>Moves what people have decided to a result that was named again because the title's cast changed.</summary>
public static class CastUpdate
{
    /// <param name="current">The result as saved, with any fixes.</param>
    /// <param name="renamed">The same groups of faces, named again from the new cast.</param>
    public static XRayDocument KeepCorrections(XRayDocument current, XRayDocument renamed)
    {
        foreach (var cluster in current.Clusters.Where(c => c.Corrected))
        {
            var person = current.People.FirstOrDefault(p => p.Id == cluster.PersonId);
            if (person is not null && renamed.People.All(p => !p.IsSameAs(person)))
            {
                // No longer in the cast, but somebody has said that this is who it is.
                renamed = renamed with { People = [.. renamed.People, person with { Id = renamed.People.Max(p => (int?)p.Id) + 1 ?? 0 }] };
            }

            renamed = renamed.WithCorrection(cluster.Id, person is null ? null : renamed.People.First(p => p.IsSameAs(person)).Id);
        }

        return renamed;
    }
}
