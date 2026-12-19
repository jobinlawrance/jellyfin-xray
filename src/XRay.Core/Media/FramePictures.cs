using System.Globalization;
using XRay.Core.Models;

namespace XRay.Core.Media;

/// <summary>Takes single pictures out of a video, as JPEG.</summary>
public sealed class FramePictures(FfmpegOptions ffmpeg)
{
    // Widens a face's box by this much on each side, so hair and chin are visible.
    private const double Margin = 0.3;

    /// <summary>One face, 160 pixels high.</summary>
    /// <exception cref="InvalidDataException">The video could not be read at that time.</exception>
    public Task<byte[]> FaceAsync(string mediaPath, XRayThumbnail face, CancellationToken cancellationToken)
    {
        var left = Math.Max(0, face.Left - (face.Width * Margin));
        var top = Math.Max(0, face.Top - (face.Height * Margin));
        var width = Math.Min(1 - left, face.Width * (1 + (2 * Margin)));
        var height = Math.Min(1 - top, face.Height * (1 + (2 * Margin)));
        var crop = string.Create(
            CultureInfo.InvariantCulture,
            $"crop=iw*{width:F4}:ih*{height:F4}:iw*{left:F4}:ih*{top:F4},scale=-2:160");
        return GrabAsync(mediaPath, face.Time, crop, cancellationToken);
    }

    /// <summary>A whole frame, scaled to a height.</summary>
    /// <exception cref="InvalidDataException">The video could not be read at that time.</exception>
    public Task<byte[]> FrameAsync(string mediaPath, double time, int height, CancellationToken cancellationToken)
        => GrabAsync(mediaPath, time, string.Create(CultureInfo.InvariantCulture, $"scale=-2:{height}"), cancellationToken);

    private async Task<byte[]> GrabAsync(string mediaPath, double time, string filter, CancellationToken cancellationToken)
    {
        // Always on the CPU: for one frame, starting the GPU takes longer than decoding.
        var arguments = FfmpegProcess.DecodeArguments(
            ffmpeg with { VaapiDevice = null },
            mediaPath,
            ["-ss", time.ToString(CultureInfo.InvariantCulture)]);
        arguments.AddRange(["-frames:v", "1", "-vf", filter, "-f", "mjpeg", "-"]);
        await using var process = FfmpegProcess.Start(ffmpeg.FfmpegPath, arguments);
        using var output = new MemoryStream();
        await process.Binary.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        await process.EnsureSuccessAsync(cancellationToken).ConfigureAwait(false);
        return output.Length > 0 ? output.ToArray() : throw new InvalidDataException($"{mediaPath} has no picture at {time} s");
    }
}
