using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Trickplay;
using XRay.Core.Media;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>Finds the pictures Jellyfin shows while scrubbing, for libraries that have them turned on.</summary>
public class TrickplayFinder(ITrickplayManager trickplay, ILibraryManager libraryManager)
{
    // Bigger pictures take longer to look at, which defeats the point.
    private const int MaxWidth = 640;

    // How far the pictures may fall short of, or run past, the title's length: they may be of an older file.
    private const double MaxLengthDifference = 0.05;

    /// <summary>Returns a title's pictures, or null if it has none, or not all of them.</summary>
    public async Task<ThumbnailSheets?> FindAsync(BaseItem item)
    {
        var sizes = await trickplay.GetTrickplayResolutions(item.Id).ConfigureAwait(false);
        var info = sizes.Values.Where(i => i.Width <= MaxWidth).MaxBy(i => i.Width) ?? sizes.Values.MinBy(i => i.Width);
        // Jellyfin leaves some of these at zero when it is interrupted while making the pictures.
        if (info is null || info.Width <= 0 || info.Height <= 0 || info.ThumbnailCount <= 0
            || info.TileWidth <= 0 || info.TileHeight <= 0 || info.Interval <= 0)
        {
            return null;
        }

        var interval = info.Interval / 1000.0;
        if (item.RunTimeTicks is { } ticks)
        {
            var length = TimeSpan.FromTicks(ticks).TotalSeconds;
            if (Math.Abs((info.ThumbnailCount * interval) - length) > (length * MaxLengthDifference) + (2 * interval))
            {
                return null;
            }
        }

        // The library's setting can change without the pictures having moved yet, so look in both places.
        var withMedia = libraryManager.GetLibraryOptions(item).SaveTrickplayWithMedia;
        foreach (var place in new[] { withMedia, !withMedia })
        {
            var files = new List<string>();
            for (var i = 0; i * info.TileWidth * info.TileHeight < info.ThumbnailCount; i++)
            {
                files.Add(await trickplay.GetTrickplayTilePathAsync(item, info.Width, i, place).ConfigureAwait(false));
            }

            if (files.TrueForAll(File.Exists))
            {
                return new ThumbnailSheets(files, info.Width, info.Height, info.TileWidth, info.TileHeight, info.ThumbnailCount, interval);
            }
        }

        return null;
    }
}
