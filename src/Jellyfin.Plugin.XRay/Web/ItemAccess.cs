using System.Security.Claims;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.XRay.Web;

internal static class ItemAccess
{
    /// <summary>The signed-in user, or an empty ID for an API key.</summary>
    public static Guid GetUserId(this ClaimsPrincipal user)
        => Guid.TryParse(user.FindFirst("Jellyfin-UserId")?.Value, out var id) ? id : Guid.Empty;

    /// <summary>Admins and API keys, as Jellyfin's own elevation policy has it.</summary>
    public static bool IsAdmin(this ClaimsPrincipal user) => user.IsInRole("Administrator");

    /// <summary>Finds a title, applying the user's library access and parental controls.</summary>
    public static Video? FindFor(this ILibraryManager libraryManager, ClaimsPrincipal user, Guid itemId)
        => user.GetUserId() is var userId && userId == Guid.Empty
            ? libraryManager.GetItemById<Video>(itemId)
            : libraryManager.GetItemById<Video>(itemId, userId);
}
