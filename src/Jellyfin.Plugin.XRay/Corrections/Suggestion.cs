namespace Jellyfin.Plugin.XRay.Corrections;

/// <summary>A viewer's fix, waiting for an admin.</summary>
/// <param name="Version">Which result it is about, as <see cref="CorrectionService.VersionOf"/> gives it.</param>
/// <param name="ClusterId">Whose name is wrong in that result.</param>
/// <param name="PersonId">Who it is in that result's cast, or null for somebody else.</param>
public sealed record Suggestion(Guid Id, Guid ItemId, string Version, int ClusterId, int? PersonId, Guid UserId, DateTime SuggestedUtc);
