using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace XRay.Core.Faces;

/// <summary>
/// Fetches further portraits of a person from TMDB and keeps them. Use one per run: after a failure it stops asking, so
/// that a wrong key or a lost connection does not hold up every title.
/// </summary>
public sealed partial class TmdbPortraits(string directory, HttpClient http, string apiKey, ILogger logger)
{
    private const int MaxPortraits = 6;

    // TMDB's terms allow keeping data for at most six months.
    private static readonly TimeSpan _keepFor = TimeSpan.FromDays(150);
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(30);
    private bool _unavailable;

    /// <summary>Paths of the person's portraits, best rated first, or none if they cannot be had.</summary>
    public async Task<IReadOnlyList<string>> FindAsync(string personId, CancellationToken cancellationToken)
    {
        if (personId.Length == 0 || !personId.All(char.IsAsciiDigit))
        {
            return [];
        }

        var folder = Path.Combine(directory, personId);
        if (Directory.Exists(folder) && DateTime.UtcNow - Directory.GetLastWriteTimeUtc(folder) < _keepFor)
        {
            return Files(folder);
        }

        if (_unavailable)
        {
            return [];
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_limit);
        try
        {
            await FetchAsync(personId, folder, limit.Token).ConfigureAwait(false);
            return Files(folder);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
            && ex is HttpRequestException or IOException or JsonException or UnauthorizedAccessException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _unavailable = true;
            var reason = ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } ? "TMDB refused the API key" : ex.Message;
            logger.LogWarning("Could not get more portraits from TMDB, going on without them: {Reason}", reason);
            return [];
        }
    }

    private static List<string> Files(string folder) => Directory.GetFiles(folder).Order(StringComparer.Ordinal).ToList();

    [GeneratedRegex(@"^/[A-Za-z0-9_-]+\.(jpg|png)$")]
    private static partial Regex PictureName();

    private async Task FetchAsync(string personId, string folder, CancellationToken cancellationToken)
    {
        // Older keys go in the address, newer tokens in a header.
        var isToken = apiKey.Contains('.', StringComparison.Ordinal);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://api.themoviedb.org/3/person/{personId}/images" + (isToken ? string.Empty : "?api_key=" + Uri.EscapeDataString(apiKey)));
        if (isToken)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var pictures = new List<string>();

        // Someone TMDB has since removed is remembered as having no portraits.
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            response.EnsureSuccessStatusCode();
            var images = await response.Content.ReadFromJsonAsync<PersonImages>(cancellationToken).ConfigureAwait(false);
            pictures.AddRange((images?.Profiles ?? []).Select(p => p.Path).OfType<string>().Where(p => PictureName().IsMatch(p)).Take(MaxPortraits));
        }

        var unfinished = folder + ".tmp";
        if (Directory.Exists(unfinished))
        {
            Directory.Delete(unfinished, recursive: true);
        }

        Directory.CreateDirectory(unfinished);
        for (var i = 0; i < pictures.Count; i++)
        {
            var content = await http.GetByteArrayAsync("https://image.tmdb.org/t/p/h632" + pictures[i], cancellationToken).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(unfinished, i + Path.GetExtension(pictures[i])), content, cancellationToken).ConfigureAwait(false);
        }

        // Renamed only once complete, so an interrupted download is never mistaken for a finished one.
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        Directory.Move(unfinished, folder);
    }

    private sealed record PersonImages([property: JsonPropertyName("profiles")] IReadOnlyList<Profile>? Profiles);

    private sealed record Profile([property: JsonPropertyName("file_path")] string? Path);
}
