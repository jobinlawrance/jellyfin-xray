using System.Globalization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using XRay.Core.Labelling;

namespace Jellyfin.Plugin.XRay.Corrections;

/// <summary>A fix in force, kept so that it can be repeated when the title is analysed again.</summary>
/// <param name="Title">Which title it is about, as <see cref="TitleOf"/> gives it.</param>
/// <param name="LostFor">The library item whose latest result it could not be repeated in, if any.</param>
public sealed record KeptFix(Guid Id, string Title, FaceFix Fix, DateTime FixedUtc, Guid? LostFor = null)
{
    /// <summary>
    /// Names a title independently of its file. Jellyfin gives an item a new ID when its file name changes, as it
    /// usually does when a better copy replaces it.
    /// </summary>
    public static string TitleOf(BaseItem item)
    {
        if (item is Episode { Series: { } series, ParentIndexNumber: { } season, IndexNumber: { } number } && ProviderIdOf(series) is { } seriesId)
        {
            return string.Create(CultureInfo.InvariantCulture, $"series-{seriesId}-s{season}e{number}");
        }

        return item is not Episode && ProviderIdOf(item) is { } id ? $"movie-{id}" : $"item-{item.Id:N}";
    }

    private static string? ProviderIdOf(BaseItem item)
        => new[] { MetadataProvider.Tmdb, MetadataProvider.Tvdb, MetadataProvider.Imdb }
            .Where(provider => !string.IsNullOrEmpty(item.GetProviderId(provider)))
            .Select(provider => $"{provider}-{item.GetProviderId(provider)}".ToLowerInvariant())
            .FirstOrDefault();
}
