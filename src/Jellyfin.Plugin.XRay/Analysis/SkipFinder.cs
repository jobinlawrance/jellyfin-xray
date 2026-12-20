using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using XRay.Core.Media;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>Finds an episode's intro and recap, which show people who are not in the story at that point.</summary>
public class SkipFinder(IMediaSegmentManager segments, ILibraryManager libraryManager)
{
    /// <summary>Returns what Jellyfin knows, which is nothing unless a plugin such as Intro Skipper has looked.</summary>
    public async Task<IReadOnlyList<TimeRange>> FindAsync(Video item)
    {
        if (libraryManager.MainVersionOf(item) is not Episode)
        {
            return [];
        }

        var found = await segments
            .GetSegmentsAsync(item, [MediaSegmentType.Intro, MediaSegmentType.Recap], libraryManager.GetLibraryOptions(item))
            .ConfigureAwait(false);
        return TimeRange.Merge(found.Select(s => new TimeRange(
            TimeSpan.FromTicks(s.StartTicks).TotalSeconds,
            TimeSpan.FromTicks(s.EndTicks).TotalSeconds)));
    }
}
