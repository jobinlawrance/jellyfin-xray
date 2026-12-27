using System.Globalization;
using System.Text.Json;
using Jellyfin.Plugin.XRay.Analysis;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;
using XRay.Core.Labelling;
using XRay.Core.Models;

namespace Jellyfin.Plugin.XRay.Corrections;

/// <summary>
/// Applies fixes to saved results, repeats them when a title is analysed again, and keeps those that viewers suggest
/// until an admin decides.
/// </summary>
public sealed class CorrectionService(
    IApplicationPaths paths,
    ILibraryManager libraryManager,
    ResultStore results,
    ILogger<CorrectionService> logger) : IDisposable
{
    // Results and suggestions are both read, changed and written back, so only one change at a time.
    private readonly SemaphoreSlim _lock = new(1);
    private List<Suggestion>? _suggestions;
    private List<KeptFix>? _fixes;

    private string SuggestionsPath => Path.Combine(paths.DataPath, "xray", "suggestions.json");

    private string FixesPath => Path.Combine(paths.DataPath, "xray", "fixes.json");

    /// <summary>Changes when a title is analysed again, which gives its clusters new numbers.</summary>
    public static string VersionOf(XRayDocument document) => document.GeneratedAt.UtcTicks.ToString(CultureInfo.InvariantCulture);

    public void Dispose() => _lock.Dispose();

    /// <summary>Returns every suggestion, oldest first. Some may be about results that have been replaced.</summary>
    public Task<IReadOnlyList<Suggestion>> GetSuggestionsAsync(CancellationToken cancellationToken)
        => LockedAsync<IReadOnlyList<Suggestion>>(async () => (await LoadAsync(cancellationToken).ConfigureAwait(false)).ToList(), cancellationToken);

    /// <summary>Names a cluster at once. Returns false if the result has changed since, or has no such cluster or person.</summary>
    public Task<bool> CorrectAsync(Video item, string version, int clusterId, int? personId, CancellationToken cancellationToken)
        => LockedAsync(() => ApplyAsync(item, version, clusterId, personId, cancellationToken), cancellationToken);

    /// <summary>Keeps a fix for an admin to decide on, in place of this user's earlier one for the same cluster.</summary>
    /// <returns>False if the result has changed since, or has no such cluster or person.</returns>
    public Task<bool> SuggestAsync(Video item, string version, int clusterId, int? personId, Guid userId, CancellationToken cancellationToken)
        => LockedAsync(
            async () =>
            {
                if (await FindAsync(item, version, clusterId, personId, cancellationToken).ConfigureAwait(false) is not { } document)
                {
                    return false;
                }

                var suggestions = (await LoadAsync(cancellationToken).ConfigureAwait(false))
                    .Where(s => s.ItemId != item.Id || (s.Version == version && (s.ClusterId != clusterId || s.UserId != userId)))
                    .ToList();

                // Going back to the name already shown takes the suggestion back.
                var cluster = document.Clusters.First(c => c.Id == clusterId);
                var shown = cluster.IsShown(Plugin.Settings.MinConfidence) ? cluster.PersonId : null;
                if (personId != shown)
                {
                    suggestions.Add(new Suggestion(Guid.NewGuid(), item.Id, version, clusterId, personId, userId, DateTime.UtcNow));
                }

                await SaveAsync(suggestions, cancellationToken).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    /// <summary>Applies a suggestion. Returns false if there is no such suggestion or it no longer fits.</summary>
    public Task<bool> ApproveAsync(Guid id, CancellationToken cancellationToken)
        => LockedAsync(
            async () => (await LoadAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(s => s.Id == id) is { } suggestion
                && libraryManager.GetItemById<Video>(suggestion.ItemId) is { } item
                && await ApplyAsync(item, suggestion.Version, suggestion.ClusterId, suggestion.PersonId, cancellationToken).ConfigureAwait(false),
            cancellationToken);

    /// <summary>Drops a suggestion. Returns false if there is none.</summary>
    public Task<bool> RejectAsync(Guid id, CancellationToken cancellationToken)
        => LockedAsync(
            async () =>
            {
                var suggestions = await LoadAsync(cancellationToken).ConfigureAwait(false);
                var rest = suggestions.Where(s => s.Id != id).ToList();
                if (rest.Count == suggestions.Count)
                {
                    return false;
                }

                await SaveAsync(rest, cancellationToken).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    /// <summary>Saves a new full result, with the fixes made to the title's earlier ones.</summary>
    public Task SaveNewAsync(Video item, XRayDocument document, CancellationToken cancellationToken)
        => LockedAsync(
            async () =>
            {
                var all = await LoadFixesAsync(cancellationToken).ConfigureAwait(false);
                var title = KeptFix.TitleOf(libraryManager.MainVersionOf(item));
                var fixes = all.Where(f => f.Title == title).ToList();
                var (corrected, placed) = FixCarrier.Carry(document, fixes.Select(f => f.Fix).ToList());
                await results.SaveAsync(item, corrected, cancellationToken).ConfigureAwait(false);
                if (fixes.Count > 0)
                {
                    // From now on they are about the faces in this result, which is where they may be changed.
                    var updated = fixes.Select((f, i) => placed[i]?.Signature is { } signature
                        ? f with { Fix = f.Fix with { Signature = signature }, LostFor = null }
                        : f with { LostFor = item.Id });
                    await SaveFixesAsync(all.Except(fixes).Concat(updated).ToList(), cancellationToken).ConfigureAwait(false);
                    logger.LogInformation("{Path}: {Placed} of {Count} earlier name fixes applied", item.Path, placed.Count(p => p is not null), fixes.Count);
                }

                return true;
            },
            cancellationToken);

    /// <summary>Saves a result that was named again from a new cast, with the fixes and suggestions made for it.</summary>
    /// <param name="version">The result it was made from.</param>
    /// <returns>False if that result has been replaced since.</returns>
    public Task<bool> SaveRenamedAsync(BaseItem item, string version, XRayDocument renamed, CancellationToken cancellationToken)
        => LockedAsync(
            async () =>
            {
                // Read again, as somebody may have fixed a name in the meantime.
                if (await results.LoadAsync(item, cancellationToken).ConfigureAwait(false) is not { Preview: false } current || VersionOf(current) != version)
                {
                    return false;
                }

                var updated = CastUpdate.KeepCorrections(current, renamed);
                await results.SaveAsync(item, updated, cancellationToken).ConfigureAwait(false);

                // The faces keep their numbers, but people do not.
                var suggestions = await LoadAsync(cancellationToken).ConfigureAwait(false);
                if (suggestions.Exists(IsAboutThis))
                {
                    await SaveAsync(suggestions.Select(s => IsAboutThis(s) ? Move(s) : s).OfType<Suggestion>().ToList(), cancellationToken).ConfigureAwait(false);
                }

                return true;

                bool IsAboutThis(Suggestion s) => s.ItemId == item.Id && s.Version == version;

                Suggestion? Move(Suggestion s)
                {
                    var wanted = current.People.FirstOrDefault(p => p.Id == s.PersonId);
                    var person = wanted is null ? null : updated.People.FirstOrDefault(p => p.IsSameAs(wanted));
                    return wanted is not null && person is null ? null : s with { Version = VersionOf(updated), PersonId = person?.Id };
                }
            },
            cancellationToken);

    /// <summary>Adds voices to the result they were learned from. Returns false if its faces have changed since.</summary>
    public Task<bool> SaveVoicesAsync(BaseItem item, XRayDocument learnedFrom, XRayVoices voices, CancellationToken cancellationToken)
        => LockedAsync(
            async () =>
            {
                // A fix approved while listening changed who the faces are, and so whose voices were learned.
                if (await results.LoadAsync(item, cancellationToken).ConfigureAwait(false) is not { Preview: false } current
                    || VersionOf(current) != VersionOf(learnedFrom)
                    || !current.Clusters.Select(c => (c.Id, c.PersonId, c.Corrected)).SequenceEqual(learnedFrom.Clusters.Select(c => (c.Id, c.PersonId, c.Corrected))))
                {
                    return false;
                }

                await results.SaveAsync(item, current with { Voices = voices }, cancellationToken).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    /// <summary>Returns the fixes that could not be repeated when their title was analysed again.</summary>
    public Task<IReadOnlyList<KeptFix>> GetLostAsync(CancellationToken cancellationToken)
        => LockedAsync<IReadOnlyList<KeptFix>>(
            async () => (await LoadFixesAsync(cancellationToken).ConfigureAwait(false)).Where(f => f.LostFor is not null).ToList(),
            cancellationToken);

    /// <summary>Drops a fix that could not be repeated. Returns false if there is none.</summary>
    public Task<bool> ForgetLostAsync(Guid id, CancellationToken cancellationToken)
        => LockedAsync(
            async () =>
            {
                var fixes = await LoadFixesAsync(cancellationToken).ConfigureAwait(false);
                var rest = fixes.Where(f => f.Id != id || f.LostFor is null).ToList();
                if (rest.Count == fixes.Count)
                {
                    return false;
                }

                await SaveFixesAsync(rest, cancellationToken).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    private async Task<bool> ApplyAsync(Video item, string version, int clusterId, int? personId, CancellationToken cancellationToken)
    {
        if (await FindAsync(item, version, clusterId, personId, cancellationToken).ConfigureAwait(false) is not { } document)
        {
            return false;
        }

        await results.SaveAsync(item, document.WithCorrection(clusterId, personId), cancellationToken).ConfigureAwait(false);

        // Results made by older versions lack signatures, so fixes to them cannot be kept.
        if (document.Clusters.First(c => c.Id == clusterId).Signature is { } signature)
        {
            var title = KeptFix.TitleOf(libraryManager.MainVersionOf(item));
            var fix = new FaceFix(signature, document.People.FirstOrDefault(p => p.Id == personId));
            var all = await LoadFixesAsync(cancellationToken).ConfigureAwait(false);

            // An earlier fix for this face may have been made in another version, where it looks slightly different.
            var earlier = all.Where(f => f.Title == title).ToList();
            var placed = FixCarrier.Carry(document, earlier.Select(f => f.Fix).ToList()).Placed;
            var replaced = earlier.Where((f, i) => placed[i]?.Id == clusterId || f.Fix.Signature.AsSpan().SequenceEqual(signature));
            await SaveFixesAsync(all.Except(replaced).Append(new KeptFix(Guid.NewGuid(), title, fix, DateTime.UtcNow)).ToList(), cancellationToken).ConfigureAwait(false);
            await RepeatInOtherVersionsAsync(item, fix, cancellationToken).ConfigureAwait(false);
        }

        // Settled, so what others suggested for it is too.
        var suggestions = await LoadAsync(cancellationToken).ConfigureAwait(false);
        var rest = suggestions.Where(s => s.ItemId != item.Id || (s.Version == version && s.ClusterId != clusterId)).ToList();
        if (rest.Count < suggestions.Count)
        {
            await SaveAsync(rest, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Applies a fix to the title's other files that have been analysed. The rest get it when they are.</summary>
    private async Task RepeatInOtherVersionsAsync(Video item, FaceFix fix, CancellationToken cancellationToken)
    {
        foreach (var version in libraryManager.VersionsOf(item).Where(v => v.Id != item.Id))
        {
            if (await results.LoadAsync(version, cancellationToken).ConfigureAwait(false) is { Preview: false } document
                && FixCarrier.Carry(document, [fix]) is var (corrected, placed)
                && placed[0] is not null)
            {
                await results.SaveAsync(version, corrected, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The result a fix is about, if it is still there and the fix makes sense for it.</summary>
    private async Task<XRayDocument?> FindAsync(Video item, string version, int clusterId, int? personId, CancellationToken cancellationToken)
        // A rough result is about to be replaced, and the fix would go with it.
        => await results.LoadAsync(item, cancellationToken).ConfigureAwait(false) is { Preview: false } document
            && VersionOf(document) == version
            && document.Clusters.Any(c => c.Id == clusterId)
            && (personId is null || document.People.Any(p => p.Id == personId))
            ? document
            : null;

    private async Task<List<Suggestion>> LoadAsync(CancellationToken cancellationToken)
    {
        return _suggestions ??= await ReadAsync<Suggestion>(SuggestionsPath, cancellationToken).ConfigureAwait(false);
    }

    private async Task SaveAsync(List<Suggestion> suggestions, CancellationToken cancellationToken)
    {
        await WriteAsync(SuggestionsPath, suggestions, cancellationToken).ConfigureAwait(false);
        _suggestions = suggestions;
    }

    private async Task<List<KeptFix>> LoadFixesAsync(CancellationToken cancellationToken)
        => _fixes ??= await ReadAsync<KeptFix>(FixesPath, cancellationToken).ConfigureAwait(false);

    private async Task SaveFixesAsync(List<KeptFix> fixes, CancellationToken cancellationToken)
    {
        await WriteAsync(FixesPath, fixes, cancellationToken).ConfigureAwait(false);
        _fixes = fixes;
    }

    private async Task<List<T>> ReadAsync<T>(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<List<T>>(stream, XRayDocument.JsonOptions, cancellationToken).ConfigureAwait(false) ?? [];
        }
        catch (JsonException ex)
        {
            // Out of the way of the next change, but still there to be rescued.
            logger.LogError(ex, "Ignoring the unreadable file {Path}, which is kept with .bad added to its name", path);
            File.Move(path, path + ".bad", overwrite: true);
            return [];
        }
    }

    private static Task WriteAsync<T>(string path, List<T> content, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return ResultStore.WriteAsync(path, content, cancellationToken);
    }

    private async Task<T> LockedAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }
}
