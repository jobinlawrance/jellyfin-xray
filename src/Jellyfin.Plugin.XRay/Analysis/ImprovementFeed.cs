using System.Text.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;
using XRay.Core.Models;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>
/// The improvements in versions newer than this one, from the list each release publishes, to tell admins what
/// updating would bring. Read at most once a day, and only from GitHub, where Jellyfin already looks for updates.
/// Nothing is sent.
/// </summary>
/// <remarks>
/// Unlike every other download, this one is not pinned by checksum: it follows the latest release, so no checksum can
/// be known in advance. It is only text for the admin's overview, checked to be a list of improvements, and never
/// changes what is analysed or run.
/// </remarks>
public class ImprovementFeed(IApplicationPaths paths, IHttpClientFactory httpClientFactory, ILogger<ImprovementFeed> logger)
{
    private const string Url = "https://github.com/jobinlawrance/jellyfin-xray/releases/latest/download/improvements.json";
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);
    private readonly SemaphoreSlim _lock = new(1, 1);

    private string CachePath => Path.Combine(paths.DataPath, "xray", "improvements-latest.json");

    // When the list was last asked for, whether or not that worked: its time of last change.
    private string AttemptPath => CachePath + ".tried";

    /// <summary>Returns nothing when checking is turned off or the list can't be had.</summary>
    public async Task<IReadOnlyList<Improvement>> NewerAsync(CancellationToken cancellationToken)
    {
        if (!Plugin.Settings.CheckForImprovements)
        {
            return [];
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A failed attempt waits a day too, also across restarts, whether or not an earlier list was had.
            var lastTry = new[] { CachePath, AttemptPath }.Where(File.Exists).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
            if (DateTime.UtcNow - lastTry > MaxAge)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AttemptPath)!);
                await File.WriteAllTextAsync(AttemptPath, string.Empty, CancellationToken.None).ConfigureAwait(false);
                try
                {
                    await DownloadAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // The page was closed mid-way: that was no real attempt, so the next visit tries again.
                    File.SetLastWriteTimeUtc(AttemptPath, lastTry == DateTime.MinValue ? DateTime.UnixEpoch : lastTry);
                    throw;
                }
            }

            if (!File.Exists(CachePath))
            {
                return [];
            }

            await using var stream = File.OpenRead(CachePath);
            return Improvements.Parse(stream).Where(i => i.Level > Improvements.Current).ToList();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            logger.LogDebug("The list of improvements in newer versions could not be read: {Error}", ex.Message);
            return [];
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task DownloadAsync(CancellationToken cancellationToken)
    {
        var http = httpClientFactory.CreateClient(NamedClient.Default);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var bytes = await http.GetByteArrayAsync(Url, timeout.Token).ConfigureAwait(false);
            using (var check = new MemoryStream(bytes))
            {
                Improvements.Parse(check);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            var temporary = CachePath + ".tmp";
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, CachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Offline, or a release without the list. Tried again tomorrow rather than at every visit, keeping the list
            // had before.
            logger.LogDebug("The list of improvements in newer versions could not be downloaded: {Error}", ex.Message);
        }
    }
}
