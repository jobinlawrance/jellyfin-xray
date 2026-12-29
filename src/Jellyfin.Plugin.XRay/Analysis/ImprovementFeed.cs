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
public class ImprovementFeed(IApplicationPaths paths, IHttpClientFactory httpClientFactory, ILogger<ImprovementFeed> logger)
{
    private const string Url = "https://github.com/jobinlawrance/jellyfin-xray/releases/latest/download/improvements.json";
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);
    private readonly SemaphoreSlim _lock = new(1, 1);

    private string CachePath => Path.Combine(paths.DataPath, "xray", "improvements-latest.json");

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
            if (!File.Exists(CachePath) || DateTime.UtcNow - File.GetLastWriteTimeUtc(CachePath) > MaxAge)
            {
                await DownloadAsync(cancellationToken).ConfigureAwait(false);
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
            // Offline, or a release without the list. Try again tomorrow rather than at every visit.
            logger.LogDebug("The list of improvements in newer versions could not be downloaded: {Error}", ex.Message);
            if (File.Exists(CachePath))
            {
                File.SetLastWriteTimeUtc(CachePath, DateTime.UtcNow);
            }
        }
    }
}
