using System.Globalization;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using XRay.Core;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>Reads a title's cast and their headshots from the library.</summary>
public class CastFinder(ILibraryManager libraryManager, ILogger<CastFinder> logger)
{
    /// <summary>Whether a title's cast has anyone who is not among these names.</summary>
    public bool HasOthersThan(Video item, IEnumerable<string> names)
        => People(item).Select(p => p.Name).Except(names).Any();

    /// <summary>Cast in billing order. An episode gets the series regulars, then its own guest stars.</summary>
    public async Task<IReadOnlyList<CastMember>> FindAsync(Video item)
    {
        var cast = new List<CastMember>();
        foreach (var person in People(item))
        {
            var entity = libraryManager.GetPerson(person.Name);
            cast.Add(new CastMember(
                person.Name,
                string.IsNullOrWhiteSpace(person.Role) ? null : person.Role,
                entity?.GetProviderId(MetadataProvider.Tmdb),
                entity?.Id.ToString("N", CultureInfo.InvariantCulture),
                entity is not null && await FindPortraitAsync(entity).ConfigureAwait(false) is { } portrait ? [portrait] : []));
        }

        return cast;
    }

    private IEnumerable<PersonInfo> People(Video item)
    {
        var title = libraryManager.MainVersionOf(item);
        var people = title is Episode { Series: { } series }
            ? libraryManager.GetPeople(series).Concat(libraryManager.GetPeople(title))
            : libraryManager.GetPeople(title);
        return people.Where(p => p.Type is PersonKind.Actor or PersonKind.GuestStar).DistinctBy(p => p.Name);
    }

    private async Task<string?> FindPortraitAsync(Person person)
    {
        if (person.GetImageInfo(ImageType.Primary, 0) is not { } image)
        {
            return null;
        }

        try
        {
            // Jellyfin stores only a link until somebody first looks at the picture.
            return image.IsLocalFile
                ? image.Path
                : (await libraryManager.ConvertImageToLocal(person, image, 0).ConfigureAwait(false)).Path;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            logger.LogWarning("Could not download the portrait of {Name}: {Error}", person.Name, ex.Message);
            return null;
        }
    }
}
