namespace XRay.Core.Media;

/// <summary>How to run ffmpeg.</summary>
public sealed record FfmpegOptions
{
    /// <summary>Path to ffmpeg 7.0 or newer (Jellyfin 10.11 bundles 7.1).</summary>
    public string FfmpegPath { get; init; } = "ffmpeg";

    public string FfprobePath { get; init; } = "ffprobe";

    /// <summary>Value for <c>-hwaccel</c>, or null for software decoding. "auto" falls back to software by itself.</summary>
    public string? HardwareAcceleration { get; init; }

    /// <summary>Decoder threads; 0 lets ffmpeg decide.</summary>
    public int Threads { get; init; }
}
