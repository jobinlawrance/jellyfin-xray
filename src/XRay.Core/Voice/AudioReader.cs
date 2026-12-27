using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using XRay.Core.Media;

namespace XRay.Core.Voice;

/// <summary>One audio track of a file.</summary>
/// <param name="Index">Position among the file's audio tracks, as ffmpeg's <c>0:a:N</c> counts them.</param>
/// <param name="Language">ISO 639-2 code from the file's tags, when it has one.</param>
/// <param name="IsOriginal">Marked as the original language in the file (Matroska's flag), not a dub.</param>
public sealed record AudioTrack(int Index, int Channels, string? Language, bool IsDefault, string? Layout, bool IsOriginal = false);

/// <summary>Reads speech-ready audio: 16 kHz mono, from the centre channel where there is one, as dialogue is mixed there.</summary>
public static class AudioReader
{
    public const int SampleRate = 16000;

    public static async Task<IReadOnlyList<AudioTrack>> ListTracksAsync(FfmpegOptions options, string mediaPath, CancellationToken cancellationToken)
    {
        await using var process = FfmpegProcess.Start(
            options.FfprobePath,
            ["-v", "error", "-select_streams", "a", "-show_entries", "stream=channels,channel_layout:stream_tags=language:stream_disposition=default,original", "-of", "json", "file:" + mediaPath]);
        var json = await process.Text.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.EnsureSuccessAsync(cancellationToken).ConfigureAwait(false);

        using var document = JsonDocument.Parse(json);
        var tracks = new List<AudioTrack>();
        if (document.RootElement.TryGetProperty("streams", out var streams))
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var channels = stream.TryGetProperty("channels", out var c) ? c.GetInt32() : 2;
                var layout = stream.TryGetProperty("channel_layout", out var l) ? l.GetString() : null;
                var language = stream.TryGetProperty("tags", out var tags) && tags.TryGetProperty("language", out var lang) ? lang.GetString() : null;
                var isDefault = stream.TryGetProperty("disposition", out var d) && d.TryGetProperty("default", out var def) && def.GetInt32() == 1;
                var isOriginal = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("original", out var original) && original.GetInt32() == 1;
                tracks.Add(new AudioTrack(tracks.Count, channels, language is "und" ? null : language, isDefault, layout, isOriginal));
            }
        }

        return tracks;
    }

    /// <summary>
    /// The track to listen to: in the title's original language if a track says so, else one the file marks as
    /// original, else the default one.
    /// </summary>
    /// <param name="originalLanguage">ISO 639-1 or 639-2 code, as TMDB gives it, or null.</param>
    public static AudioTrack? Choose(IReadOnlyList<AudioTrack> tracks, string? originalLanguage)
    {
        if (originalLanguage is not null)
        {
            var wanted = Iso639.ToThreeLetter(originalLanguage);
            var match = tracks.Where(t => t.Language is not null && Iso639.ToThreeLetter(t.Language) == wanted)
                .OrderByDescending(t => t.IsDefault).ThenByDescending(t => t.Channels).FirstOrDefault();
            if (match is not null)
            {
                return match;
            }
        }

        return tracks.FirstOrDefault(t => t.IsOriginal) ?? tracks.FirstOrDefault(t => t.IsDefault) ?? tracks.FirstOrDefault();
    }

    /// <summary>Decodes a whole track into memory: about 230 MB for a two-hour film.</summary>
    /// <param name="duration">The title's length in seconds, to make room once.</param>
    public static async Task<short[]> ReadAsync(FfmpegOptions options, string mediaPath, AudioTrack track, double duration, CancellationToken cancellationToken)
    {
        List<string> arguments = ["-hide_banner", "-nostdin", "-v", "error", "-i", "file:" + mediaPath];
        arguments.AddRange(OutputArguments(track));
        arguments.Add("-");
        await using var process = FfmpegProcess.Start(options.FfmpegPath, arguments);
        var audio = new short[(int)Math.Ceiling(duration * SampleRate)];
        await FillAsync(process.Binary, audio, 0, cancellationToken).ConfigureAwait(false);

        // Anything past the expected length is dropped, but ffmpeg must still finish.
        await process.Binary.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
        await process.EnsureSuccessAsync(cancellationToken).ConfigureAwait(false);
        return audio;
    }

    /// <summary>Reads raw 16-bit samples into <paramref name="audio"/> from <paramref name="offset"/> until either ends.</summary>
    internal static async Task FillAsync(Stream stream, short[] audio, int offset, CancellationToken cancellationToken)
    {
        var buffer = new byte[1 << 16];
        var carry = 0;
        while (offset < audio.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(carry), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return;
            }

            var bytes = carry + read;
            var count = Math.Min(bytes / sizeof(short), audio.Length - offset);
            MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, count * sizeof(short))).CopyTo(audio.AsSpan(offset));
            offset += count;

            // An odd byte waits for its other half.
            carry = bytes - (count * sizeof(short));
            if (carry > 0)
            {
                buffer.AsSpan(count * sizeof(short), carry).CopyTo(buffer);
            }
        }
    }

    /// <summary>
    /// ffmpeg output options turning <paramref name="track"/> into speech-ready audio, raw 16-bit; the output's name
    /// follows them. Also used as a second output of the run that reads the video.
    /// </summary>
    public static IReadOnlyList<string> OutputArguments(AudioTrack track)
    {
        var filter = track.Channels == 1 ? "anull"
            : HasCentre(track) ? "pan=mono|c0=FC"
            : "pan=mono|c0=0.5*c0+0.5*c1";
        return ["-map", "0:a:" + track.Index.ToString(CultureInfo.InvariantCulture), "-vn", "-sn", "-dn",
            "-af", filter + ",aresample=" + SampleRate.ToString(CultureInfo.InvariantCulture), "-ac", "1", "-f", "s16le"];
    }

    /// <summary>16-bit samples as floats from -1 to 1.</summary>
    public static void ToFloat(ReadOnlySpan<short> samples, Span<float> into)
    {
        for (var i = 0; i < samples.Length; i++)
        {
            into[i] = samples[i] / 32768f;
        }
    }

    private static bool HasCentre(AudioTrack track)
        => track.Channels >= 3 && (track.Layout is null || track.Layout.Contains('5') || track.Layout.Contains('7') || track.Layout.Contains("3.") || track.Layout.Contains("6.") || track.Layout.Contains("FC", StringComparison.Ordinal));
}

/// <summary>Turns the two-letter language codes TMDB uses into the three-letter ones in media files.</summary>
internal static class Iso639
{
    private static readonly Dictionary<string, string> TwoToThree = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "eng", ["fr"] = "fra", ["de"] = "deu", ["es"] = "spa", ["it"] = "ita", ["ja"] = "jpn", ["ko"] = "kor",
        ["zh"] = "zho", ["hi"] = "hin", ["ru"] = "rus", ["pt"] = "por", ["nl"] = "nld", ["sv"] = "swe", ["da"] = "dan",
        ["no"] = "nor", ["fi"] = "fin", ["pl"] = "pol", ["tr"] = "tur", ["ar"] = "ara", ["he"] = "heb", ["th"] = "tha",
        ["ta"] = "tam", ["te"] = "tel", ["ml"] = "mal", ["ur"] = "urd", ["cs"] = "ces", ["el"] = "ell", ["hu"] = "hun",
        ["id"] = "ind", ["vi"] = "vie", ["uk"] = "ukr", ["ro"] = "ron", ["fa"] = "fas", ["bn"] = "ben", ["kn"] = "kan"
    };

    // Files may use the bibliographic codes instead.
    private static readonly Dictionary<string, string> Bibliographic = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fre"] = "fra", ["ger"] = "deu", ["chi"] = "zho", ["dut"] = "nld", ["cze"] = "ces", ["gre"] = "ell", ["per"] = "fas", ["rum"] = "ron"
    };

    public static string ToThreeLetter(string code)
        => code.Length == 2 && TwoToThree.TryGetValue(code, out var three) ? three
            : Bibliographic.TryGetValue(code, out var terminology) ? terminology
            : code.ToLowerInvariant();
}
