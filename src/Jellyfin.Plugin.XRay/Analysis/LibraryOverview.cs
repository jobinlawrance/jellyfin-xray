using System.Globalization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Plugin.XRay.Analysis;

public enum TitleState
{
    Waiting,

    /// <summary>Has a rough result made from trickplay images.</summary>
    Preview,
    Analysed
}

/// <param name="Started">The full analysis has begun and will carry on from where it stopped.</param>
/// <param name="AnalysedUtc">When the saved result was made.</param>
/// <param name="ReadOnlyMedia">The result could not be saved next to the media.</param>
public sealed record TitleOverview(Guid Id, string Title, TitleState State, bool Started, DateTime? AnalysedUtc, bool ReadOnlyMedia);

/// <summary>Says which titles in the chosen libraries have X-Ray data, going by what is saved.</summary>
public class LibraryOverview(AnalysisQueue queue, ResultStore store)
{
    /// <summary>Returns every title in the order they are analysed.</summary>
    public async Task<IReadOnlyList<TitleOverview>> GetAsync(CancellationToken cancellationToken)
    {
        var titles = new List<TitleOverview>();
        foreach (var item in queue.Titles(Plugin.Settings.LibraryIds))
        {
            var result = await store.SummarizeAsync(item, cancellationToken).ConfigureAwait(false);
            titles.Add(new TitleOverview(
                item.Id,
                Describe(item),
                result is null ? TitleState.Waiting : result.Preview ? TitleState.Preview : TitleState.Analysed,
                result is null or { Preview: true } && File.Exists(store.ProgressPath(item)),
                result?.GeneratedAt.UtcDateTime,
                await store.IsAwayFromMediaAsync(item, cancellationToken).ConfigureAwait(false)));
        }

        return titles;
    }

    public static string Describe(BaseItem item)
        => item is Episode episode
            ? string.Create(CultureInfo.InvariantCulture, $"{episode.SeriesName} S{episode.ParentIndexNumber:00}E{episode.IndexNumber:00}")
            : item.Name;
}
