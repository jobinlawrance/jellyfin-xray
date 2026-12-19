using System.Globalization;
using System.Text.Json;
using Jellyfin.Plugin.XRay.Analysis;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;
using XRay.Core.Models;

namespace Jellyfin.Plugin.XRay.Corrections;

/// <summary>Applies fixes to saved results, and keeps those that viewers suggest until an admin decides.</summary>
public sealed class CorrectionService(
    IApplicationPaths paths,
    ILibraryManager libraryManager,
    ResultStore results,
    ILogger<CorrectionService> logger) : IDisposable
{
    // Results and suggestions are both read, changed and written back, so only one change at a time.
    private readonly SemaphoreSlim _lock = new(1);
    private List<Suggestion>? _suggestions;

    private string SuggestionsPath => Path.Combine(paths.DataPath, "xray", "suggestions.json");

    /// <summary>Changes when a title is analysed again, which gives its clusters new numbers.</summary>
    public static string VersionOf(XRayDocument document) => document.GeneratedAt.UtcTicks.ToString(CultureInfo.InvariantCulture);

    public void Dispose() => _lock.Dispose();

    /// <summary>Returns every suggestion, oldest first. Some may be about results that have been replaced.</summary>
    public Task<IReadOnlyList<Suggestion>> GetSuggestionsAsync(CancellationToken cancellationToken)
        => LockedAsync<IReadOnlyList<Suggestion>>(async () => (await LoadAsync(cancellationToken).ConfigureAwait(false)).ToList(), cancellationToken);

    /// <summary>Names a cluster at once. Returns false if the result has changed since, or has no such cluster or person.</summary>
    public Task<bool> CorrectAsync(BaseItem item, string version, int clusterId, int? personId, CancellationToken cancellationToken)
        => LockedAsync(() => ApplyAsync(item, version, clusterId, personId, cancellationToken), cancellationToken);

    /// <summary>Keeps a fix for an admin to decide on, in place of this user's earlier one for the same cluster.</summary>
    /// <returns>False if the result has changed since, or has no such cluster or person.</returns>
    public Task<bool> SuggestAsync(BaseItem item, string version, int clusterId, int? personId, Guid userId, CancellationToken cancellationToken)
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

    private async Task<bool> ApplyAsync(BaseItem item, string version, int clusterId, int? personId, CancellationToken cancellationToken)
    {
        if (await FindAsync(item, version, clusterId, personId, cancellationToken).ConfigureAwait(false) is not { } document)
        {
            return false;
        }

        await results.SaveAsync(item, document.WithCorrection(clusterId, personId), cancellationToken).ConfigureAwait(false);

        // Settled, so what others suggested for it is too.
        var suggestions = await LoadAsync(cancellationToken).ConfigureAwait(false);
        var rest = suggestions.Where(s => s.ItemId != item.Id || (s.Version == version && s.ClusterId != clusterId)).ToList();
        if (rest.Count < suggestions.Count)
        {
            await SaveAsync(rest, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>The result a fix is about, if it is still there and the fix makes sense for it.</summary>
    private async Task<XRayDocument?> FindAsync(BaseItem item, string version, int clusterId, int? personId, CancellationToken cancellationToken)
        // A rough result is about to be replaced, and the fix would go with it.
        => await results.LoadAsync(item, cancellationToken).ConfigureAwait(false) is { Preview: false } document
            && VersionOf(document) == version
            && document.Clusters.Any(c => c.Id == clusterId)
            && (personId is null || document.People.Any(p => p.Id == personId))
            ? document
            : null;

    private async Task<List<Suggestion>> LoadAsync(CancellationToken cancellationToken)
    {
        if (_suggestions is null && File.Exists(SuggestionsPath))
        {
            try
            {
                await using var stream = File.OpenRead(SuggestionsPath);
                _suggestions = await JsonSerializer.DeserializeAsync<List<Suggestion>>(stream, XRayDocument.JsonOptions, cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                logger.LogError(ex, "Ignoring the unreadable suggestions in {Path}", SuggestionsPath);
            }
        }

        return _suggestions ??= [];
    }

    private async Task SaveAsync(List<Suggestion> suggestions, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SuggestionsPath)!);
        await ResultStore.WriteAsync(SuggestionsPath, suggestions, cancellationToken).ConfigureAwait(false);
        _suggestions = suggestions;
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
