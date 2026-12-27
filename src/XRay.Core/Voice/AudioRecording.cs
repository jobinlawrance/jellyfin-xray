using System.Globalization;
using System.Runtime.InteropServices;

namespace XRay.Core.Voice;

/// <summary>
/// Audio saved while the video is read, as raw 16 kHz 16-bit mono. Each run writes its own part, named by where it
/// starts, so an analysis that is stopped and carries on later still ends up with the whole track.
/// </summary>
public sealed class AudioRecording(string folder)
{
    private const int BytesPerSecond = AudioReader.SampleRate * sizeof(short);

    public string Folder => folder;

    /// <summary>Where the part starting at <paramref name="start"/> seconds goes, creating the folder.</summary>
    public string PartFrom(double start)
    {
        Directory.CreateDirectory(folder);
        var milliseconds = (long)Math.Round(start * 1000);
        return Path.Combine(folder, milliseconds.ToString("D10", CultureInfo.InvariantCulture) + ".s16");
    }

    /// <summary>Removes every part, for a fresh start.</summary>
    public void Clear()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// The whole track, parts laid at their start time, a later part winning where they overlap. Gaps (none unless
    /// a part was lost) are silence.
    /// </summary>
    /// <returns>Null if nothing was recorded.</returns>
    public async Task<short[]?> AssembleAsync(double duration, CancellationToken cancellationToken)
    {
        var parts = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.s16")
                .Select(path => (Path: path, Start: long.TryParse(Path.GetFileNameWithoutExtension(path), NumberStyles.None, CultureInfo.InvariantCulture, out var ms) ? ms / 1000.0 : -1))
                .Where(p => p.Start >= 0)
                .OrderBy(p => p.Start)
                .ToList()
            : [];
        if (parts.Count == 0)
        {
            return null;
        }

        var audio = new short[(int)Math.Ceiling(duration * AudioReader.SampleRate)];
        foreach (var (path, start) in parts)
        {
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var samples = MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, bytes.Length & ~1));
            var offset = (int)Math.Round(start * AudioReader.SampleRate);
            if (offset < audio.Length)
            {
                samples[..Math.Min(samples.Length, audio.Length - offset)].CopyTo(audio.AsSpan(offset));
            }
        }

        return audio;
    }

    /// <summary>Seconds recorded so far, roughly, from the size of the parts.</summary>
    public double Recorded => Directory.Exists(folder)
        ? Directory.GetFiles(folder, "*.s16").Sum(path => new FileInfo(path).Length) / (double)BytesPerSecond
        : 0;
}
