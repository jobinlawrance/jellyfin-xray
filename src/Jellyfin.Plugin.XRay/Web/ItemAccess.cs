using System.Security.Claims;
using Jellyfin.Plugin.XRay.Analysis;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.XRay.Web;

internal static class ItemAccess
{
    /// <summary>The signed-in user, or an empty ID for an API key.</summary>
    public static Guid GetUserId(this ClaimsPrincipal user)
        => Guid.TryParse(user.FindFirst("Jellyfin-UserId")?.Value, out var id) ? id : Guid.Empty;

    /// <summary>The device the request comes from, as it named itself when signing in.</summary>
    public static string? GetDeviceId(this ClaimsPrincipal user) => user.FindFirst("Jellyfin-DeviceId")?.Value;

    /// <summary>Admins and API keys, as Jellyfin's own elevation policy has it.</summary>
    public static bool IsAdmin(this ClaimsPrincipal user) => user.IsInRole("Administrator");

    /// <summary>Finds a title, applying the user's library access and parental controls.</summary>
    public static Video? FindFor(this ILibraryManager libraryManager, ClaimsPrincipal user, Guid itemId)
    {
        if (libraryManager.GetItemById<Video>(itemId) is not { } item)
        {
            return null;
        }

        // A second file in the same folder has no rating or library of its own, so the main one there decides.
        var userId = user.GetUserId();
        return userId == Guid.Empty || libraryManager.GetItemById<Video>(libraryManager.OwnerOf(item).Id, userId) is not null ? item : null;
    }
}
