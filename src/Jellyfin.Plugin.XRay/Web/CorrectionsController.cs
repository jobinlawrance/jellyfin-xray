using System.ComponentModel.DataAnnotations;
using Jellyfin.Plugin.XRay.Analysis;
using Jellyfin.Plugin.XRay.Corrections;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using XRay.Core.Media;
using XRay.Core.Models;

namespace Jellyfin.Plugin.XRay.Web;

/// <param name="Person">Index into <see cref="FacesResponse.People"/> of the name viewers see, or null if they see none.</param>
/// <param name="Suggested">True if this user has suggested a fix that is still waiting.</param>
/// <param name="SuggestedPerson">Who they suggested, or null for somebody not in the cast.</param>
/// <param name="Pictures">How many pictures there are of this person.</param>
/// <param name="Appearances">When they are on screen, as pairs of start and end.</param>
public sealed record FaceGroupResponse(
    int Id,
    int? Person,
    bool Suggested,
    int? SuggestedPerson,
    int Pictures,
    IReadOnlyList<double[]> Appearances);

/// <param name="Version">To be sent back with a fix, so that it cannot land on a newer result.</param>
/// <param name="AppliesAtOnce">True for admins, whose fixes need no approval.</param>
public sealed record FacesResponse(string Version, bool AppliesAtOnce, IReadOnlyList<PersonResponse> People, IReadOnlyList<FaceGroupResponse> Faces);

/// <param name="Person">Index into <see cref="FacesResponse.People"/>, or null for somebody not in the cast.</param>
public sealed record NameRequest([Required] string Version, int? Person);

/// <param name="Current">The name viewers see now, if any.</param>
/// <param name="Suggested">The name suggested, or null for somebody not in the cast.</param>
public sealed record SuggestionResponse(
    Guid Id,
    Guid ItemId,
    string Title,
    string Version,
    int FaceId,
    int Pictures,
    PersonResponse? Current,
    PersonResponse? Suggested,
    string? User);

/// <param name="Person">Who the face had been fixed to, or null for somebody not in the cast.</param>
public sealed record LostFixResponse(Guid Id, Guid ItemId, string Title, PersonResponse? Person);

/// <summary>Fixing wrong names: anyone who can watch a title can suggest, admins decide.</summary>
[ApiController]
[Route("XRay")]
[Authorize]
public class CorrectionsController(
    ILibraryManager libraryManager,
    IUserManager userManager,
    IMediaEncoder encoder,
    ResultStore store,
    CorrectionService corrections,
    ILogger<CorrectionsController> logger) : ControllerBase
{
    // Each picture runs ffmpeg, and a page asks for dozens at once.
    private static readonly SemaphoreSlim _pictureLimit = new(2);

    /// <summary>Everyone found in a title, named or not.</summary>
    [HttpGet("Items/{itemId}/Faces")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FacesResponse>> GetFaces(Guid itemId, CancellationToken cancellationToken)
    {
        if (await FindAsync(itemId, cancellationToken).ConfigureAwait(false) is not var (_, document))
        {
            return NotFound();
        }

        var version = CorrectionService.VersionOf(document);
        var userId = User.GetUserId();
        var mine = (await corrections.GetSuggestionsAsync(cancellationToken).ConfigureAwait(false))
            .Where(s => s.ItemId == itemId && s.UserId == userId && s.Version == version)
            .ToDictionary(s => s.ClusterId);
        return new FacesResponse(
            version,
            User.IsAdmin(),
            document.People.Select(PersonResponse.Of).ToList(),
            document.Clusters
                .Select(c => new FaceGroupResponse(
                    c.Id,
                    c.IsShown(Plugin.Settings.MinConfidence) ? c.PersonId : null,
                    mine.ContainsKey(c.Id),
                    mine.GetValueOrDefault(c.Id)?.PersonId,
                    c.Thumbnails.Count,
                    c.Appearances.Select(a => new[] { a.Start, a.End }).ToList()))
                .ToList());
    }

    /// <summary>A picture of someone found in a title.</summary>
    [HttpGet("Items/{itemId}/Faces/{faceId}/Pictures/{index}")]
    [Produces("image/jpeg")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetPicture(Guid itemId, int faceId, int index, [FromQuery, Required] string version, CancellationToken cancellationToken)
    {
        if (await FindAsync(itemId, cancellationToken).ConfigureAwait(false) is not var (item, document)
            || CorrectionService.VersionOf(document) != version
            || document.Clusters.FirstOrDefault(c => c.Id == faceId)?.Thumbnails.ElementAtOrDefault(index) is not { } thumbnail)
        {
            return NotFound();
        }

        var waiting = true;
        try
        {
            await _pictureLimit.WaitAsync(cancellationToken).ConfigureAwait(false);
            waiting = false;
            var pictures = new FramePictures(new FfmpegOptions { FfmpegPath = encoder.EncoderPath, FfprobePath = encoder.ProbePath });
            var picture = await pictures.FaceAsync(item.Path, thumbnail, cancellationToken).ConfigureAwait(false);

            // The version is in the address, so it never goes out of date.
            Response.Headers.CacheControl = "private, max-age=604800, immutable";
            return File(picture, "image/jpeg");
        }
        catch (InvalidDataException ex)
        {
            logger.LogWarning("Could not take a picture from {Path}: {Error}", item.Path, ex.Message);
            return NotFound();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The page was closed, which Jellyfin would otherwise log as an error. Nobody sees this answer.
            return NoContent();
        }
        finally
        {
            if (!waiting)
            {
                _pictureLimit.Release();
            }
        }
    }

    /// <summary>Says who someone is. Takes effect at once for admins and is a suggestion from anyone else.</summary>
    [HttpPost("Items/{itemId}/Faces/{faceId}/Name")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> SetName(Guid itemId, int faceId, [FromBody, Required] NameRequest request, CancellationToken cancellationToken)
    {
        if (libraryManager.FindFor(User, itemId) is not { } item)
        {
            return NotFound();
        }

        var accepted = User.IsAdmin()
            ? await corrections.CorrectAsync(item, request.Version, faceId, request.Person, cancellationToken).ConfigureAwait(false)
            : await corrections.SuggestAsync(item, request.Version, faceId, request.Person, User.GetUserId(), cancellationToken).ConfigureAwait(false);
        return accepted ? NoContent() : Conflict();
    }

    /// <summary>Fixes waiting for an admin, oldest first.</summary>
    [HttpGet("Suggestions")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SuggestionResponse>>> GetSuggestions(CancellationToken cancellationToken)
    {
        var found = new List<SuggestionResponse>();
        foreach (var title in (await corrections.GetSuggestionsAsync(cancellationToken).ConfigureAwait(false)).GroupBy(s => s.ItemId))
        {
            if (await FindAsync(title.Key, cancellationToken).ConfigureAwait(false) is not var (item, document))
            {
                continue;
            }

            var version = CorrectionService.VersionOf(document);
            foreach (var suggestion in title.Where(s => s.Version == version))
            {
                var cluster = document.Clusters.First(c => c.Id == suggestion.ClusterId);
                found.Add(new SuggestionResponse(
                    suggestion.Id,
                    item.Id,
                    LibraryOverview.Describe(item),
                    version,
                    cluster.Id,
                    cluster.Thumbnails.Count,
                    cluster.IsShown(Plugin.Settings.MinConfidence) ? Person(cluster.PersonId) : null,
                    Person(suggestion.PersonId),
                    userManager.GetUserById(suggestion.UserId)?.Username));
            }

            PersonResponse? Person(int? id) => document.People.FirstOrDefault(p => p.Id == id) is { } person ? PersonResponse.Of(person) : null;
        }

        return found;
    }

    [HttpPost("Suggestions/{id}/Approve")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> Approve(Guid id, CancellationToken cancellationToken)
        => await corrections.ApproveAsync(id, cancellationToken).ConfigureAwait(false) ? NoContent() : Conflict();

    [HttpDelete("Suggestions/{id}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> Reject(Guid id, CancellationToken cancellationToken)
        => await corrections.RejectAsync(id, cancellationToken).ConfigureAwait(false) ? NoContent() : NotFound();

    /// <summary>Fixes that could not be repeated when their title was analysed again.</summary>
    [HttpGet("LostFixes")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<LostFixResponse>>> GetLostFixes(CancellationToken cancellationToken)
        => (await corrections.GetLostAsync(cancellationToken).ConfigureAwait(false))
            .Select(fix => libraryManager.FindFor(User, fix.LostFor!.Value) is { } item
                ? new LostFixResponse(fix.Id, item.Id, LibraryOverview.Describe(item), fix.Fix.Person is { } person ? PersonResponse.Of(person) : null)
                : null)
            .OfType<LostFixResponse>()
            .ToList();

    [HttpDelete("LostFixes/{id}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> ForgetLostFix(Guid id, CancellationToken cancellationToken)
        => await corrections.ForgetLostAsync(id, cancellationToken).ConfigureAwait(false) ? NoContent() : NotFound();

    /// <summary>A title the user may see and its result. Rough results are left out, as they cannot be fixed.</summary>
    private async Task<(Video Item, XRayDocument Document)?> FindAsync(Guid itemId, CancellationToken cancellationToken)
        => libraryManager.FindFor(User, itemId) is { } item
            && await store.LoadAsync(item, cancellationToken).ConfigureAwait(false) is { Preview: false } document
            ? (item, document)
            : null;
}
