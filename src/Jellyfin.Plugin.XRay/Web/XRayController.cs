using System.Reflection;
using Jellyfin.Plugin.XRay.Analysis;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using XRay.Core.Models;

namespace Jellyfin.Plugin.XRay.Web;

/// <param name="Id">The person's Jellyfin item ID, for their picture.</param>
public sealed record PersonResponse(string? Id, string Name, string? Role);

/// <param name="People">Indexes into <see cref="XRayResponse.People"/>, in billing order.</param>
public sealed record SceneResponse(double Start, double End, IReadOnlyList<int> People);

public sealed record XRayResponse(IReadOnlyList<PersonResponse> People, IReadOnlyList<SceneResponse> Scenes);

[ApiController]
[Route("XRay")]
public class XRayController(ILibraryManager libraryManager, ResultStore store, AnalysisStatus status, LibraryOverview overview) : ControllerBase
{
    /// <summary>Who is in each scene of a title.</summary>
    [HttpGet("Items/{itemId}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<XRayResponse>> GetItem(Guid itemId, CancellationToken cancellationToken)
    {
        // Passing the user applies their library access and parental controls. API keys have no user.
        _ = Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var userId);
        var item = userId == Guid.Empty ? libraryManager.GetItemById<Video>(itemId) : libraryManager.GetItemById<Video>(itemId, userId);
        if (item is null || await store.LoadAsync(item, cancellationToken).ConfigureAwait(false) is not { } document)
        {
            return NotFound();
        }

        return new XRayResponse(
            document.People.Select(p => new PersonResponse(p.JellyfinId, p.Name, p.Role)).ToList(),
            Timeline.Build(document, Plugin.Settings.MinConfidence).Select(s => new SceneResponse(s.Start, s.End, s.People)).ToList());
    }

    /// <summary>What the analysis is doing. Admins only, since it names titles.</summary>
    [HttpGet("Status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<AnalysisSnapshot> GetStatus() => status.Current;

    /// <summary>Which titles have X-Ray data. Admins only, since it names titles.</summary>
    [HttpGet("Titles")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TitleOverview>>> GetTitles(CancellationToken cancellationToken)
        => Ok(await overview.GetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>The overlay script. Public, like the rest of the web client: it holds no data.</summary>
    [HttpGet("client.js")]
    [AllowAnonymous]
    public ActionResult GetScript()
        => File(Assembly.GetExecutingAssembly().GetManifestResourceStream("client.js")!, "text/javascript; charset=utf-8");
}
