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

        if (!document.Preview && !Plugin.Settings.KeepFrames && File.Exists(FramesPath(item)))
        {
            File.Delete(FramesPath(item));
        }
    }

    /// <summary>
    /// Where a title's frames are kept: in the server's data folder, never beside the media, and never served to
    /// anyone. They are only for X-Ray to look at again.
    /// </summary>
    public string FramesPath(BaseItem item) => XRayPipeline.FramesPathOf(ProgressPath(item))!;

    /// <summary>Drops a title's kept analysis data, as when it can't be used.</summary>
    public void DeleteKeptData(BaseItem item) => File.Delete(ProgressPath(item));

    /// <summary>Drops a title's kept frames, as when they can't be used.</summary>
    public void DeleteKeptFrames(BaseItem item) => File.Delete(FramesPath(item));

    /// <summary>Whether the title's frames were kept, so newer models can look at them without the video.</summary>
    public bool HasKeptFrames(BaseItem item) => File.Exists(FramesPath(item));

    /// <summary>Whether what was seen in the title was kept, so improvements can reach it without the video.</summary>
    public bool HasKeptData(BaseItem item) => File.Exists(ProgressPath(item));

    /// <summary>
    /// Deletes analysis data kept from before the title's result was made, which no longer matches it: a fresh
    /// analysis must not just reuse it. Data written later belongs to an analysis under way and stays.
    /// </summary>
    public void DeleteDataOlderThan(BaseItem item, DateTimeOffset generatedAt)
    {
        var stale = new[] { ProgressPath(item), FramesPath(item) }
            .Where(path => File.Exists(path) && File.GetLastWriteTimeUtc(path) <= generatedAt.UtcDateTime);
        foreach (var path in stale)
        {
            File.Delete(path);
        }
    }

    /// <summary>How many titles have analysis data and frames kept, and how much space each takes.</summary>
    public KeptSpace KeptData()
    {
        if (!Directory.Exists(ProgressFolder))
        {
            return new KeptSpace(0, 0, 0, 0);
        }

        var folder = new DirectoryInfo(ProgressFolder);
        var logs = folder.GetFiles("*.bin");
        var frames = folder.GetFiles("*.bin.frames");
        return new KeptSpace(logs.Length, logs.Sum(f => f.Length), frames.Length, frames.Sum(f => f.Length));
    }

    /// <summary>
    /// Deletes what is kept of every title but these: progress, analysis data, frames, audio. Analysed titles keep
    /// their analysis data and frames as the settings say.
    /// </summary>
    /// <param name="working">Titles being analysed or listened to, which keep everything.</param>
    /// <param name="analysed">Titles with a full result.</param>
    public void DeleteProgressExcept(IEnumerable<BaseItem> working, IEnumerable<BaseItem> analysed, bool keepData, bool keepFrames)
    {
        if (!Directory.Exists(ProgressFolder))
        {
            return;
        }

        var busy = working.Select(ProgressPath).ToHashSet();
        var done = analysed.Select(ProgressPath).ToHashSet();
        var keptLogs = busy.Concat(keepData ? done : []).ToHashSet();
        var keptFrames = busy.Concat(keepFrames ? done : []).Select(p => XRayPipeline.FramesPathOf(p)!).ToHashSet();
        foreach (var path in Directory.GetFiles(ProgressFolder, "*.bin").Where(p => !keptLogs.Contains(p)))
        {
            File.Delete(path);
        }

        foreach (var path in Directory.GetFiles(ProgressFolder, "*.bin.frames").Where(p => !keptFrames.Contains(p)))
        {
            File.Delete(path);
        }

        // Looking at kept frames again, for titles no longer waiting for it.
        foreach (var path in Directory.GetFiles(ProgressFolder, "*.bin.redo").Where(p => !busy.Contains(p[..^".redo".Length])))
        {
            File.Delete(path);
        }

        // Audio recorded for voices.
        foreach (var path in Directory.GetDirectories(ProgressFolder, "*.bin.audio").Where(p => !busy.Contains(p[..^".audio".Length])))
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

/// <summary>What is kept of analysed titles, and the space it takes.</summary>
public sealed record KeptSpace(int DataTitles, long DataBytes, int FrameTitles, long FrameBytes);
