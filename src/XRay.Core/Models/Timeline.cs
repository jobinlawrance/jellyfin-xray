using XRay.Core.Media;

namespace XRay.Core.Models;

/// <summary>A span during which the same people are on screen.</summary>
public sealed record XRaySegment(double Start, double End, IReadOnlyList<int> People);

/// <summary>Turns clusters into what viewers see.</summary>
public static class Timeline
{
    /// <param name="document">The analysis.</param>
    /// <param name="minConfidence">Clusters below this are hidden, as are unidentified ones.</param>
    /// <param name="maxGap">Absences up to this many seconds (a reverse shot, a turned head) are bridged.</param>
    public static IReadOnlyList<XRaySegment> Build(XRayDocument document, double minConfidence, double maxGap = 4)
    {
        var events = new List<(double Time, int Person, bool Enters)>();
        var people = document.Clusters
            .Where(c => c.PersonId is not null && c.Confidence >= minConfidence)
            .GroupBy(c => c.PersonId!.Value);
        foreach (var person in people)
        {
            foreach (var range in TimeRange.Merge(person.SelectMany(c => c.Appearances), maxGap))
            {
                events.Add((range.Start, person.Key, true));
                events.Add((range.End, person.Key, false));
            }
        }

        var segments = new List<XRaySegment>();
        var present = new SortedSet<int>();
        var start = 0.0;
        foreach (var moment in events.GroupBy(e => e.Time).OrderBy(g => g.Key))
        {
            if (present.Count > 0)
            {
                segments.Add(new XRaySegment(start, moment.Key, [.. present]));
            }

            // Leave before entering, so nobody is dropped by touching ranges.
            foreach (var change in moment.OrderBy(e => e.Enters))
            {
                _ = change.Enters ? present.Add(change.Person) : present.Remove(change.Person);
            }

            start = moment.Key;
        }

        return segments;
    }
}
