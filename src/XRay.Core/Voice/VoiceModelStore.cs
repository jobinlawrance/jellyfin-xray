using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using XRay.Core.Faces;

namespace XRay.Core.Voice;

public sealed record VoiceModelPaths(string SpeechDetector, string VoiceEmbedder);

/// <summary>
/// Downloads the voice models on first use: Silero VAD to find speech (MIT) and 3D-Speaker's CAM++ to fingerprint voices
/// (Apache 2.0, trained on VoxCeleb). About 32 MB together, each pinned by checksum.
/// </summary>
public sealed class VoiceModelStore(string directory, HttpClient http, ILogger logger, IProgress<DownloadProgress>? progress = null)
{
    // Pinned to a commit: the measurements on Charade were made with this exact file.
    private static readonly Model _detector = new(
        "silero_vad.onnx",
        "https://github.com/snakers4/silero-vad/raw/57053ec6ef95ab4704d380e3ff5b98c2f093586c/src/silero_vad/data/silero_vad.onnx",
        "f6f4407b41e05e277e7f5cfd9b9ae957b1dfe763c6076a934734c0b448e09b31");

    private static readonly Model _embedder = new(
        "campplus_sv_en_voxceleb_16k.onnx",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/3dspeaker_speech_campplus_sv_en_voxceleb_16k.onnx",
        "98daf9bcf1c8abf3db374fec4c27a5eda7c58705bb3f180d057b085a72a88bb5");

    /// <summary>Returns verified model files, downloading any that are missing or damaged.</summary>
    public async Task<VoiceModelPaths> EnsureAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        foreach (var model in new[] { _detector, _embedder })
        {
            var path = Path.Combine(directory, model.File);
            if (await MatchesAsync(path, model.Hash, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            logger.LogInformation("Downloading the voice model {File} from {Url}", model.File, model.Url);
            var temporary = path + ".tmp";
            try
            {
                await Download.ToFileAsync(http, model.Url, temporary, "voice models", progress, cancellationToken).ConfigureAwait(false);
                if (!await MatchesAsync(temporary, model.Hash, cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidDataException($"{model.File} failed its checksum.");
                }

                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        return new VoiceModelPaths(Path.Combine(directory, _detector.File), Path.Combine(directory, _embedder.File));
    }

    private static async Task<bool> MatchesAsync(string path, string expected, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return string.Equals(Convert.ToHexStringLower(hash), expected, StringComparison.Ordinal);
    }

    private sealed record Model(string File, string Url, string Hash);
}
