using XRay.Core.Media;

namespace XRay.Core.Models;

/// <summary>A scene and everyone seen in it, in billing order.</summary>
public sealed record XRaySegment(double Start, double End, IReadOnlyList<int> People);

/// <summary>Turns clusters into what viewers see.</summary>
public static class Timeline
{
    // Appearances end exactly on cuts, so a smaller overlap is only rounding.
    private const double MinOverlap = 0.1;

    /// <summary>
    /// Lists each person for the whole of any scene they appear in, so names hold steady while the camera cuts
    /// back and forth. Scenes with nobody to show are left out.
    /// </summary>
    /// <param name="document">The analysis.</param>
    /// <param name="minConfidence">Clusters below this are hidden, as are unidentified ones.</param>
    public static IReadOnlyList<XRaySegment> Build(XRayDocument document, double minConfidence)
    {
        var shown = document.Clusters.Where(c => c.PersonId is not null && c.Confidence >= minConfidence).ToList();
        return document.Scenes
            .Select(scene => new XRaySegment(
                scene.Start,
                scene.End,
                shown.Where(c => c.Appearances.Any(a => Math.Min(a.End, scene.End) - Math.Max(a.Start, scene.Start) >= MinOverlap))
                    .Select(c => c.PersonId!.Value)
                    .Distinct()
                    .Order()
                    .ToList()))
            .Where(segment => segment.People.Count > 0)
            .ToList();
    }
}
