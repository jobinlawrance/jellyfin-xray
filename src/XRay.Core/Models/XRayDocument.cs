using System.Text.Json;
using System.Text.Json.Serialization;
using XRay.Core.Media;

namespace XRay.Core.Models;

/// <summary>The saved result for one media file.</summary>
public sealed record XRayDocument
{
    /// <summary>Raised whenever older files can no longer be read.</summary>
    public const int CurrentVersion = 1;

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public int Version { get; init; } = CurrentVersion;

    /// <summary>True for a rough result made from thumbnails, to show until the video itself has been analysed.</summary>
    public bool Preview { get; init; }

    public required DateTimeOffset GeneratedAt { get; init; }

    public required double Duration { get; init; }

    /// <summary>Identifies the exact file analysed, so a replacement is noticed.</summary>
    public required MediaFingerprint Media { get; init; }

    /// <summary>The cast that clusters were matched against, in billing order.</summary>
    public required IReadOnlyList<XRayPerson> People { get; init; }

    /// <summary>Contiguous scenes covering the whole title.</summary>
    public required IReadOnlyList<TimeRange> Scenes { get; init; }

    /// <summary>Everyone found, named or not. Corrections work on these.</summary>
    public required IReadOnlyList<XRayCluster> Clusters { get; init; }

    /// <summary>Returns a copy in which someone has said who a cluster is, which settles it.</summary>
    /// <param name="clusterId">The <see cref="XRayCluster.Id"/>.</param>
    /// <param name="personId">The <see cref="XRayPerson.Id"/>, or null for somebody not in the cast.</param>
    public XRayDocument WithCorrection(int clusterId, int? personId) => this with
    {
        Clusters = Clusters
            .Select(c => c.Id == clusterId ? c with { PersonId = personId, Confidence = personId is null ? 0 : 1, Corrected = true } : c)
            .ToList()
    };
}

/// <summary>Size and modification time of a media file.</summary>
public sealed record MediaFingerprint(long Size, DateTime ModifiedUtc)
{
    public static MediaFingerprint Of(string path)
    {
        var file = new FileInfo(path);
        return new MediaFingerprint(file.Length, file.LastWriteTimeUtc);
    }
}

/// <param name="Id">Key used within the document.</param>
/// <param name="TmdbId">TMDB person ID, when known.</param>
/// <param name="JellyfinId">Jellyfin person item ID, when known.</param>
public sealed record XRayPerson(int Id, string Name, string? Role, string? TmdbId, string? JellyfinId)
{
    /// <summary>Whether this is the same person in another result, where they may have another number.</summary>
    public bool IsSameAs(XRayPerson other)
        => TmdbId is not null && other.TmdbId is not null ? TmdbId == other.TmdbId : Name == other.Name;
}

/// <param name="Id">Stable within the document.</param>
/// <param name="PersonId">The matching <see cref="XRayPerson.Id"/>, or null if unidentified.</param>
/// <param name="Similarity">Cosine similarity to the best portrait, or to the named cluster it resembles.</param>
/// <param name="Thumbnails">Where to crop pictures of this person: clearest first, each from a different moment.</param>
/// <param name="Appearances">When they are on screen.</param>
/// <param name="Corrected">True once a person rather than the analysis has said who this is.</param>
/// <param name="Signature">What they look like, to find them again in another file. Missing from older results.</param>
public sealed record XRayCluster(
    int Id,
    int? PersonId,
    double Confidence,
    double Similarity,
    IReadOnlyList<XRayThumbnail> Thumbnails,
    IReadOnlyList<TimeRange> Appearances,
    bool Corrected = false,
    byte[]? Signature = null)
{
    /// <summary>Whether viewers see the name.</summary>
    public bool IsShown(double minConfidence) => PersonId is not null && Confidence >= minConfidence;
}

/// <summary>A face position; coordinates are fractions of the frame, so they hold at any resolution.</summary>
public sealed record XRayThumbnail(double Time, double Left, double Top, double Width, double Height);

/// <summary>The start of an <see cref="XRayDocument"/>, for when the rest is not needed.</summary>
public sealed record XRaySummary(
    int Version,
    bool Preview,
    DateTimeOffset GeneratedAt,
    MediaFingerprint Media,
    IReadOnlyList<XRaySummary.Person> People,
    IReadOnlyList<XRaySummary.Face>? Clusters = null)
{
    /// <summary>How many different people viewers see named, as the overlay lists them.</summary>
    public int NamedPeople(double minConfidence) => (Clusters ?? [])
        .Where(face => face.PersonId is not null && face.Confidence >= minConfidence)
        .Select(face => face.PersonId)
        .Distinct()
        .Count();

    public sealed record Person(string Name);

    /// <summary>The part of an <see cref="XRayCluster"/> that says whether viewers see its name.</summary>
    public sealed record Face(int? PersonId, double Confidence);
}
