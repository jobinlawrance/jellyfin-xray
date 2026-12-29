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

    /// <summary>
    /// The <see cref="Improvements"/> the faces reflect: <see cref="Improvements.Current"/> when they were found or
    /// last improved, 0 for results made before levels (version 0.1.21).
    /// </summary>
    public int Level { get; init; }

    public required double Duration { get; init; }

    /// <summary>Identifies the exact file analysed, so a replacement is noticed.</summary>
    public required MediaFingerprint Media { get; init; }

    /// <summary>The cast that clusters were matched against, in billing order.</summary>
    public required IReadOnlyList<XRayPerson> People { get; init; }

    /// <summary>Contiguous scenes covering the whole title.</summary>
    public required IReadOnlyList<TimeRange> Scenes { get; init; }

    /// <summary>Everyone found, named or not. Corrections work on these.</summary>
    public required IReadOnlyList<XRayCluster> Clusters { get; init; }

    /// <summary>Who speaks when (beta). Missing from results made without voice matching.</summary>
    public XRayVoices? Voices { get; init; }

    /// <summary>
    /// Returns a copy in which someone has said who a cluster is, which settles it. Voices, learned from the faces,
    /// are dropped, to be listened to again.
    /// </summary>
    /// <param name="clusterId">The <see cref="XRayCluster.Id"/>.</param>
    /// <param name="personId">The <see cref="XRayPerson.Id"/>, or null for somebody not in the cast.</param>
    public XRayDocument WithCorrection(int clusterId, int? personId) => this with
    {
        Clusters = Clusters
            .Select(c => c.Id == clusterId ? c with { PersonId = personId, Confidence = personId is null ? 0 : 1, Corrected = true } : c)
            .ToList(),
        Voices = null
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
    IReadOnlyList<XRaySummary.Face>? Clusters = null,
    XRaySummary.Heard? Voices = null,
    int Level = 0)
{
    /// <summary>How many different people viewers see named, as the overlay lists them.</summary>
    public int NamedPeople(double minConfidence) => (Clusters ?? [])
        .Where(face => face.PersonId is not null && face.Confidence >= minConfidence)
        .Select(face => face.PersonId)
        .Distinct()
        .Count();

    /// <summary>Whether its faces can be named again without the video, as <c>XRayPipeline.CanRename</c> says.</summary>
    public bool CanRename => !Preview && Clusters is { } faces && faces.All(face => face.Signature);

    public sealed record Person(string Name);

    /// <summary>The part of an <see cref="XRayCluster"/> that says whether viewers see its name.</summary>
    /// <param name="Signature">Whether it has a signature; the signature itself is skipped unread.</param>
    public sealed record Face(int? PersonId, double Confidence, [property: JsonConverter(typeof(PresenceConverter))] bool Signature = false);

    /// <summary>Reads only whether a value is there.</summary>
    private sealed class PresenceConverter : JsonConverter<bool>
    {
        public override bool HandleNull => true;

        public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var present = reader.TokenType != JsonTokenType.Null;
            reader.Skip();
            return present;
        }

        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options)
            => throw new NotSupportedException("Summaries are only read.");
    }

    /// <summary>The part of <see cref="XRayVoices"/> that says voices were listened to, and how it went.</summary>
    public sealed record Heard(double Speech, double NamedSpeech, IReadOnlyList<Voice> People, int Level = 0);

    public sealed record Voice(int PersonId);
}

/// <summary>What voice matching heard in a title, learned from the faces seen at the same time.</summary>
/// <param name="AudioTrack">Which audio track was listened to, counted among the file's audio tracks from 0.</param>
/// <param name="Language">That track's language, if the file says.</param>
/// <param name="Speech">Seconds of speech found.</param>
/// <param name="NamedSpeech">Seconds of it said by someone recognised.</param>
/// <param name="Segments">Stretches of speech, each by one voice; <c>PersonId</c> is null where nobody was recognised.</param>
/// <param name="People">Each recognised voice: whose it is and what it sounds like.</param>
/// <param name="Faces">Faces nobody recognised, named because one person's voice is heard whenever they are seen.</param>
/// <param name="Level">The <see cref="Improvements"/> level the voices were learned at; 0 before version 0.1.21.</param>
public sealed record XRayVoices(
    int AudioTrack,
    string? Language,
    double Speech,
    double NamedSpeech,
    IReadOnlyList<XRayVoiceSegment> Segments,
    IReadOnlyList<XRayVoice> People,
    IReadOnlyList<XRayFaceByVoice> Faces,
    int Level = 0);

/// <param name="Similarity">How alike the voice is to the person's learned one, from 0 to 1.</param>
public sealed record XRayVoiceSegment(double Start, double End, int? PersonId, double Similarity);

/// <param name="Seeds">Stretches heard while only this person's face was on screen, which the voice was learned from.</param>
/// <param name="Signature">The learned voice, to recognise it in other titles. Never leaves the server.</param>
public sealed record XRayVoice(int PersonId, int Seeds, byte[] Signature);

/// <param name="Share">Of the time the face is on screen while someone speaks, how much is this person's voice.</param>
/// <param name="Costume">
/// Named as a costume or mask: the face looks like nobody in the cast, but its wearer's voice is the one heard with it,
/// and their part names two identities (such as "Peter Parker / Spider-Man"). Since version 0.1.21.
/// </param>
public sealed record XRayFaceByVoice(int ClusterId, int PersonId, double Share, bool Costume = false);

