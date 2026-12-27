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
    /// <param name="useVoices">
    /// Beta: also count people heard speaking in a scene they are seen in, and faces named by their voice.
    /// </param>
    public static IReadOnlyList<XRaySegment> Build(XRayDocument document, double minConfidence, IReadOnlyList<TimeRange>? skip = null, bool useVoices = false)
    {
        skip = TimeRange.Merge(skip ?? []);
        var stays = Presence(document, minConfidence, useVoices)
            .SelectMany(person => Stays(person.Value.SelectMany(a => a.Without(skip)), document.Scenes)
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

    /// <summary>When each person is seen, and with voices, heard.</summary>
    private static Dictionary<int, List<TimeRange>> Presence(XRayDocument document, double minConfidence, bool useVoices)
    {
        var voices = useVoices ? document.Voices : null;
        var byVoice = (voices?.Faces ?? []).ToDictionary(f => f.ClusterId, f => f.PersonId);
        var seen = document.Clusters
            .Select(c => (Person: c.IsShown(minConfidence) ? c.PersonId : byVoice.TryGetValue(c.Id, out var p) ? p : (int?)null, c.Appearances))
            .Where(c => c.Person is not null)
            .GroupBy(c => c.Person!.Value, c => c.Appearances)
            .ToDictionary(g => g.Key, g => g.SelectMany(a => a).ToList());
        if (voices is null)
        {
            return seen;
        }

        // Only in a scene they are also seen in: a voice alone may be a narrator, a phone call or a flashback.
        foreach (var segment in voices.Segments)
        {
            if (segment.PersonId is { } person
                && seen.TryGetValue(person, out var faces)
                && document.Scenes.FirstOrDefault(s => segment.Start >= s.Start && segment.Start < s.End) is { End: > 0 } scene
                && faces.Exists(f => f.Start < scene.End && f.End > scene.Start))
            {
                faces.Add(new TimeRange(segment.Start, segment.End));
            }
        }

        return seen;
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
