using System.Text.Json;
using System.Text.Json.Serialization;

namespace XRay.Core.Models;

/// <summary>What applying an improvement to an analysed title takes, cheapest first.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ImprovementNeeds>))]
public enum ImprovementNeeds
{
    /// <summary>Naming the saved faces again, as when the cast grows.</summary>
    Names,

    /// <summary>Grouping and naming again what was seen, from the kept analysis data; else the video is read again.</summary>
    Faces,

    /// <summary>Listening again, for titles that have voices.</summary>
    Voices,

    /// <summary>
    /// Looking at the frames again with new models, from the kept frames (1280 pixels wide); else the video is read
    /// again, which waits for the admin.
    /// </summary>
    Frames,

    /// <summary>
    /// Reading the video again, for what kept frames can't give: other frames, or another size. Waits for the admin.
    /// </summary>
    Video
}

/// <summary>
/// A change in a version of X-Ray that makes titles analysed by earlier versions better once it is applied to them.
/// </summary>
/// <param name="Level">Rises by one with each improvement. Results record the level they were made at.</param>
/// <param name="Since">The version of X-Ray that brought it.</param>
public sealed record Improvement(int Level, string Since, ImprovementNeeds Needs, string Summary);

/// <summary>The improvements this version knows, read from improvements.json, which each release also publishes.</summary>
public static class Improvements
{
    private static readonly Lazy<IReadOnlyList<Improvement>> Known = new(() =>
    {
        using var stream = typeof(Improvements).Assembly.GetManifestResourceStream("XRay.Core.Models.improvements.json")
            ?? throw new InvalidOperationException("improvements.json is missing from the assembly.");
        return Parse(stream);
    });

    public static IReadOnlyList<Improvement> All => Known.Value;

    /// <summary>The level of a result made now.</summary>
    public static int Current => All.Count == 0 ? 0 : All.Max(i => i.Level);

    /// <summary>Reads a list in the format of improvements.json. Throws <see cref="JsonException"/> if it is not one.</summary>
    public static IReadOnlyList<Improvement> Parse(Stream json)
    {
        var file = JsonSerializer.Deserialize<ImprovementsFile>(json, XRayDocument.JsonOptions)
            ?? throw new JsonException("The list of improvements is empty.");
        if (file.Format != 1)
        {
            throw new JsonException($"Unknown format {file.Format} of the list of improvements.");
        }

        if (file.Improvements is null || file.Improvements.Any(i => i is null || i.Summary is null || i.Since is null))
        {
            throw new JsonException("The list of improvements has missing entries.");
        }

        return file.Improvements.OrderBy(i => i.Level).ToList();
    }

    private sealed record ImprovementsFile(int Format, IReadOnlyList<Improvement> Improvements);
}
