using System.Reflection;
using Jellyfin.Plugin.XRay.Analysis;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using XRay.Core.Models;

namespace Jellyfin.Plugin.XRay.Web;

/// <param name="Id">The person's Jellyfin item ID, for their picture.</param>
public sealed record PersonResponse(string? Id, string Name, string? Role)
{
    internal static PersonResponse Of(XRayPerson person) => new(person.JellyfinId, person.Name, person.Role);
}

/// <param name="People">Indexes into <see cref="XRayResponse.People"/>, in billing order.</param>
public sealed record SceneResponse(double Start, double End, IReadOnlyList<int> People);

/// <param name="Preview">True for a rough result, whose names cannot be fixed yet.</param>
public sealed record XRayResponse(bool Preview, IReadOnlyList<PersonResponse> People, IReadOnlyList<SceneResponse> Scenes);

/// <param name="Version">The plugin's version, such as 0.1.10.</param>
public sealed record InfoResponse(string Version);

/// <param name="Id">The version being played, which has X-Ray data of its own.</param>
/// <param name="Known">False while the player has not said yet which version it plays, so this is only the one asked about.</param>
public sealed record PlayingResponse(Guid Id, bool Known);

[ApiController]
[Route("XRay")]
public class XRayController(ILibraryManager libraryManager, ISessionManager sessions, ResultStore store, SkipFinder skipFinder, AnalysisStatus status, LibraryOverview overview, DiagnosticsReport diagnostics) : ControllerBase
{
    /// <summary>Lets other apps find out whether the plugin is installed, and what it can do.</summary>
    [HttpGet("Info")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<InfoResponse> GetInfo()
        // The fourth number only says which Jellyfin the build is for.
        => new InfoResponse(typeof(Plugin).Assembly.GetName().Version!.ToString(3));

    /// <summary>Who is in each scene of a title.</summary>
    [HttpGet("Items/{itemId}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<XRayResponse>> GetItem(Guid itemId, CancellationToken cancellationToken)
    {
        if (libraryManager.FindFor(User, itemId) is not { } item
            || await store.LoadAsync(item, cancellationToken).ConfigureAwait(false) is not { } document)
        {
            return NotFound();
        }

        // Asked again because intros are often found only after the analysis.
        var skip = await skipFinder.FindAsync(item).ConfigureAwait(false);
        return new XRayResponse(
            document.Preview,
            document.People.Select(PersonResponse.Of).ToList(),
            Timeline.Build(document, Plugin.Settings.MinConfidence, skip, Plugin.Settings.UseVoices).Select(s => new SceneResponse(s.Start, s.End, s.People)).ToList());
    }

    /// <summary>Which version of a title this device is playing. The web player's page only names the title.</summary>
    [HttpGet("Items/{itemId}/Playing")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<PlayingResponse> GetPlaying(Guid itemId)
    {
        if (libraryManager.FindFor(User, itemId) is not { } item)
        {
            return NotFound();
        }

        var versions = libraryManager.VersionsOf(item).Select(v => v.Id).ToList();
        if (versions.Count < 2)
        {
            return new PlayingResponse(itemId, true);
        }

        var (userId, deviceId) = (User.GetUserId(), User.GetDeviceId());
        var playing = sessions.Sessions
            .Where(s => s.DeviceId == deviceId && s.UserId == userId && s.NowPlayingItem is { } now && versions.Contains(now.Id))
            .Select(s => Guid.TryParse(s.PlayState?.MediaSourceId, out var id) ? id : Guid.Empty)
            .FirstOrDefault(versions.Contains);
        return playing == Guid.Empty ? new PlayingResponse(itemId, false) : new PlayingResponse(playing, true);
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

    /// <summary>
    /// What improvements this version and newer ones bring to titles analysed earlier, and how many titles each would
    /// reach without or only with reading their video again. Admins only.
    /// </summary>
    [HttpGet("Improvements")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ImprovementsReport>> GetImprovements(CancellationToken cancellationToken)
        => Ok(await overview.GetImprovementsAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// A report for bug reports, in Markdown: versions, system, settings, progress and X-Ray's recent warnings and errors,
    /// with titles, names and paths hidden. Admins only.
    /// </summary>
    [HttpGet("Diagnostics")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [Produces("text/plain")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult> GetDiagnostics(CancellationToken cancellationToken)
        => Content(await diagnostics.BuildAsync(cancellationToken).ConfigureAwait(false), "text/plain; charset=utf-8");

    /// <summary>The overlay script. Public, like the rest of the web client: it holds no data.</summary>
    [HttpGet("client.js")]
    [AllowAnonymous]
    public ActionResult GetScript()
        => File(Assembly.GetExecutingAssembly().GetManifestResourceStream("client.js")!, "text/javascript; charset=utf-8");
}
