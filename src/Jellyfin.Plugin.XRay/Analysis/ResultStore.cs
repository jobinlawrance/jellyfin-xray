using System.Text.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using Microsoft.Extensions.Logging;
using XRay.Core.Models;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>Keeps results next to the media, or in the server's data folder when the media is read-only.</summary>
public class ResultStore(IApplicationPaths paths, ILogger<ResultStore> logger)
{
    /// <summary>Returns the result for the file as it is now, or null if it is missing, outdated or unreadable.</summary>
    public async Task<XRayDocument?> LoadAsync(BaseItem item, CancellationToken cancellationToken)
    {
        if (!File.Exists(item.Path))
        {
            return null;
        }

        var current = MediaFingerprint.Of(item.Path);
        foreach (var path in new[] { PathNextTo(item), FallbackPath(item) }.Where(File.Exists))
        {
            try
            {
                await using var stream = File.OpenRead(path);
                var document = await JsonSerializer.DeserializeAsync<XRayDocument>(stream, XRayDocument.JsonOptions, cancellationToken).ConfigureAwait(false);
                if (document?.Version == XRayDocument.CurrentVersion && document.Media == current)
                {
                    return document;
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Ignoring the unreadable X-Ray file {Path}", path);
            }
        }

        return null;
    }

    public async Task SaveAsync(BaseItem item, XRayDocument document, CancellationToken cancellationToken)
    {
        try
        {
            await WriteAsync(PathNextTo(item), document, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var fallback = FallbackPath(item);
            logger.LogWarning("Could not write next to {Media} ({Error}), so its X-Ray data is in {Path}", item.Path, ex.Message, fallback);
            Directory.CreateDirectory(Path.GetDirectoryName(fallback)!);
            await WriteAsync(fallback, document, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string PathNextTo(BaseItem item) => Path.ChangeExtension(item.Path, ".xray.json");

    /// <summary>Writes to a temporary file first, so a crash never leaves half a result.</summary>
    private static async Task WriteAsync(string path, XRayDocument document, CancellationToken cancellationToken)
    {
        var temporary = path + ".tmp";
        try
        {
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, document, XRayDocument.JsonOptions, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private string FallbackPath(BaseItem item) => Path.Combine(paths.DataPath, "xray", "results", $"{item.Id:N}.json");
}
