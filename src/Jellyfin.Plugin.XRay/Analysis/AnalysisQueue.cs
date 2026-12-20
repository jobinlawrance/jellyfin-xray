using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>Decides which titles to analyse, and in what order.</summary>
public class AnalysisQueue(ILibraryManager libraryManager, IUserManager userManager, IUserDataManager userDataManager)
{
    private static readonly TimeSpan _newlyAdded = TimeSpan.FromDays(14);

    /// <summary>Newly added titles first, then those watched most recently, then everything else by date added. Includes every version.</summary>
    public IReadOnlyList<Video> Titles(Guid[] libraryIds)
    {
        if (libraryIds.Length == 0)
        {
            return [];
        }

        var users = userManager.GetUsers().ToList();
        var newSince = DateTime.UtcNow - _newlyAdded;
        var titles = libraryManager
            .GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Episode],
                AncestorIds = libraryIds,
                IsVirtualItem = false,
                Recursive = true
            })
            .OfType<Video>()
            .Select(item => (Item: item, Watched: users.Max(user => userDataManager.GetUserData(user, item)?.LastPlayedDate)))
            .OrderByDescending(t => t.Item.DateCreated >= newSince)
            .ThenByDescending(t => t.Item.DateCreated >= newSince ? t.Item.DateCreated : DateTime.MinValue)
            .ThenByDescending(t => t.Watched ?? DateTime.MinValue)
            .ThenByDescending(t => t.Item.DateCreated)
            .Select(t => t.Item)
            .ToList();
        return libraryManager.WithOtherVersions(titles)
            .Where(item => item.IsFileProtocol && File.Exists(item.Path))
            .ToList();
    }
}
