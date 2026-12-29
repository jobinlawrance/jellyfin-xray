using System.Collections.Concurrent;
using System.Text.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using Microsoft.Extensions.Logging;
using XRay.Core;
using XRay.Core.Models;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>Keeps results next to the media, or in the server's data folder when the media is read-only.</summary>
public class ResultStore(IApplicationPaths paths, ILogger<ResultStore> logger)
{
    // Keyed by path. Reading every result takes a while in a large library, and they rarely change.
    private readonly ConcurrentDictionary<string, (DateTime Written, XRaySummary? Summary)> _summaries = new();

    private string ProgressFolder => Path.Combine(paths.DataPath, "xray", "progress");

    /// <summary>Where to keep what has been seen of a title until its result is saved.</summary>
    public string ProgressPath(BaseItem item) => Path.Combine(ProgressFolder, $"{item.Id:N}.bin");

    /// <summary>Returns the result for the file as it is now, or null if it is missing, outdated or unreadable.</summary>
    public async Task<XRayDocument?> LoadAsync(BaseItem item, CancellationToken cancellationToken)
        => await FindAsync(item, cancellationToken).ConfigureAwait(false) is var (path, _)
            ? await ReadAsync<XRayDocument>(path, cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>As <see cref="LoadAsync"/>, but returns only what kind of result it is.</summary>
    public async Task<XRaySummary?> SummarizeAsync(BaseItem item, CancellationToken cancellationToken)
        => (await FindAsync(item, cancellationToken).ConfigureAwait(false))?.Summary;

    /// <summary>Whether the title's result had to be kept in the data folder because the media is read-only.</summary>
    public async Task<bool> IsAwayFromMediaAsync(BaseItem item, CancellationToken cancellationToken)
        => await FindAsync(item, cancellationToken).ConfigureAwait(false) is var (path, _) && path == FallbackPath(item);

    /// <summary>Saves a result. A full one replaces everything kept for the title so far.</summary>
    public async Task SaveAsync(BaseItem item, XRayDocument document, CancellationToken cancellationToken)
    {
        var fallback = FallbackPath(item);
        try
        {
            await WriteAsync(PathNextTo(item), document, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not write next to {Media} ({Error}), so its X-Ray data is in {Path}", item.Path, ex.Message, fallback);
            Directory.CreateDirectory(Path.GetDirectoryName(fallback)!);
            await WriteAsync(fallback, document, cancellationToken).ConfigureAwait(false);
        }

        if (!document.Preview && !Plugin.Settings.KeepAnalysisData && File.Exists(ProgressPath(item)))
        {
            File.Delete(ProgressPath(item));
        }
    }

    /// <summary>Whether what was seen in the title was kept, so improvements can reach it without the video.</summary>
    public bool HasKeptData(BaseItem item) => File.Exists(ProgressPath(item));

    /// <summary>
    /// Deletes analysis data kept from before the title's result was made, which no longer matches it: a fresh
    /// analysis must not just reuse it. Data written later belongs to an analysis under way and stays.
    /// </summary>
    public void DeleteDataOlderThan(BaseItem item, DateTimeOffset generatedAt)
    {
        var path = ProgressPath(item);
        if (File.Exists(path) && File.GetLastWriteTimeUtc(path) <= generatedAt.UtcDateTime)
        {
            File.Delete(path);
        }
    }

    /// <summary>How many titles have analysis data kept, and how much space it takes.</summary>
    public (int Titles, long Bytes) KeptData()
    {
        if (!Directory.Exists(ProgressFolder))
        {
            return (0, 0);
        }

        var files = new DirectoryInfo(ProgressFolder).GetFiles("*.bin");
        return (files.Length, files.Sum(f => f.Length));
    }

    /// <summary>Deletes progress, and kept analysis data, of every title but these.</summary>
    public void DeleteProgressExcept(IEnumerable<BaseItem> items)
    {
        if (!Directory.Exists(ProgressFolder))
        {
            return;
        }

        var kept = items.Select(ProgressPath).ToList();
        foreach (var path in Directory.GetFiles(ProgressFolder, "*.bin").Except(kept))
        {
            File.Delete(path);
        }

        // Audio recorded for voices.
        foreach (var path in Directory.GetDirectories(ProgressFolder, "*.bin.audio").Except(kept.Select(p => XRayPipeline.AudioFolderOf(p)!)))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    /// <summary>Writes to a temporary file first, so a crash never leaves half a file.</summary>
    internal static async Task WriteAsync<T>(string path, T content, CancellationToken cancellationToken)
    {
        var temporary = path + ".tmp";
        try
        {
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, content, XRayDocument.JsonOptions, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private static string PathNextTo(BaseItem item) => Path.ChangeExtension(item.Path, ".xray.json");

    /// <summary>The best result for the file as it is now: a full one wherever it is, or else a preview.</summary>
    private async Task<(string Path, XRaySummary Summary)?> FindAsync(BaseItem item, CancellationToken cancellationToken)
    {
        if (!File.Exists(item.Path))
        {
            return null;
        }

        var media = MediaFingerprint.Of(item.Path);
        (string Path, XRaySummary Summary)? preview = null;
        foreach (var path in new[] { PathNextTo(item), FallbackPath(item) }.Where(File.Exists))
        {
            var written = File.GetLastWriteTimeUtc(path);
            if (!_summaries.TryGetValue(path, out var known) || known.Written != written)
            {
                known = (written, await ReadAsync<XRaySummary>(path, cancellationToken).ConfigureAwait(false));
                _summaries[path] = known;
            }

            if (known.Summary is { Version: XRayDocument.CurrentVersion } summary && summary.Media == media)
            {
                if (!summary.Preview)
                {
                    return (path, summary);
                }

                preview ??= (path, summary);
            }
        }

        return preview;
    }

    private async Task<T?> ReadAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<T>(stream, XRayDocument.JsonOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Ignoring the unreadable X-Ray file {Path}", path);
            return null;
        }
    }

    private string FallbackPath(BaseItem item) => Path.Combine(paths.DataPath, "xray", "results", $"{item.Id:N}.json");
}
