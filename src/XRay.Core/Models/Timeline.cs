using XRay.Core.Media;

namespace XRay.Core.Models;

/// <summary>A stretch of the title and everyone to list during it, in billing order.</summary>
public sealed record XRaySegment(double Start, double End, IReadOnlyList<int> People);

/// <summary>Turns clusters into what viewers see.</summary>
public static class Timeline
{
    // Names stay up a little after someone is last seen, so they can be read and do not flicker.
    private const double Hold = 15;

    // Long enough for a conversation to cut away and back.
    private const double MaxGap = 45;

    // Scene boundaries are not always right, so a short absence does not count as leaving even across one.
    private const double MaxGapBetweenScenes = 15;

    /// <summary>
    /// Lists people from when they appear until shortly after they leave, keeping them while the camera briefly
    /// cuts away. Nobody is held past the end of the scene they were last seen in. Stretches with nobody to show
    /// are left out.
    /// </summary>
    /// <param name="document">The analysis.</param>
    /// <param name="minConfidence">Clusters below this are hidden, as are unidentified ones.</param>
    /// <param name="skip">Ranges to leave out, such as intros. Being seen only there does not count.</param>
    public static IReadOnlyList<XRaySegment> Build(XRayDocument document, double minConfidence, IReadOnlyList<TimeRange>? skip = null)
    {
        skip = TimeRange.Merge(skip ?? []);
        var stays = document.Clusters
            .Where(c => c.IsShown(minConfidence))
            .GroupBy(c => c.PersonId!.Value, c => c.Appearances)
            .SelectMany(person => Stays(person.SelectMany(a => a).SelectMany(a => a.Without(skip)), document.Scenes)
                .SelectMany(stay => stay.Without(skip))
                .Select(range => (Person: person.Key, Range: range)))
            .ToList();
        var changes = stays.SelectMany(s => new[] { s.Range.Start, s.Range.End }).Distinct().Order().ToList();
        return changes
            .Zip(changes.Skip(1), (start, end) => new XRaySegment(
                start,
                end,
                stays.Where(s => s.Range.Start <= start && s.Range.End >= end).Select(s => s.Person).Distinct().Order().ToList()))
            .Where(segment => segment.People.Count > 0)
            .ToList();
    }

    private static IEnumerable<TimeRange> Stays(IEnumerable<TimeRange> appearances, IReadOnlyList<TimeRange> scenes)
    {
        TimeRange? open = null;
        foreach (var next in appearances.OrderBy(a => a.Start))
        {
            if (open is not { } stay)
            {
                open = next;
                continue;
            }

            var sameScene = next.Start < SceneEnd(scenes, stay.End);
            if (next.Start - stay.End <= (sameScene ? MaxGap : MaxGapBetweenScenes))
            {
                open = new TimeRange(stay.Start, Math.Max(stay.End, next.End));
                continue;
            }

            yield return Held(stay, scenes);
            open = next;
        }

        if (open is { } last)
        {
            yield return Held(last, scenes);
        }
    }

    private static TimeRange Held(TimeRange stay, IReadOnlyList<TimeRange> scenes)
        => new(stay.Start, Math.Max(stay.End, Math.Min(stay.End + Hold, SceneEnd(scenes, stay.End))));

    /// <summary>The end of the scene that a shot ending at <paramref name="time"/> belongs to.</summary>
    private static double SceneEnd(IReadOnlyList<TimeRange> scenes, double time)
        => scenes.FirstOrDefault(s => time > s.Start && time <= s.End) is { End: > 0 } scene ? scene.End : time;
}
