using Microsoft.ML.OnnxRuntime;

namespace XRay.Core.Voice;

/// <summary>Finds the speech in a title's audio and fingerprints each short stretch of it, on the CPU.</summary>
public sealed class VoiceAnalyzer : IDisposable
{
    private readonly SessionOptions _options;
    private readonly SpeechDetector _detector;
    private readonly VoiceEmbedder _embedder;

    /// <param name="threads">Inference threads; 0 uses half the machine's cores.</param>
    public VoiceAnalyzer(VoiceModelPaths models, int threads = 0)
    {
        _options = new SessionOptions
        {
            IntraOpNumThreads = threads > 0 ? threads : Math.Max(1, Environment.ProcessorCount / 2),
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };

        // Idle worker threads spin by default, which would burn CPU that playback needs.
        _options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        try
        {
            _detector = new SpeechDetector(models.SpeechDetector, _options);
            _embedder = new VoiceEmbedder(models.VoiceEmbedder, _options);
        }
        catch
        {
            _detector?.Dispose();
            _options.Dispose();
            throw;
        }
    }

    /// <summary>Voice samples across the audio, centred on the title's average, and the seconds of speech found.</summary>
    /// <param name="audio">16 kHz mono, 16-bit.</param>
    /// <param name="pause">Called now and then with the time worked, to give way to others.</param>
    public async Task<(IReadOnlyList<VoiceSample> Samples, double Speech)> ListenAsync(
        short[] audio,
        Func<TimeSpan, CancellationToken, Task>? pause,
        CancellationToken cancellationToken)
    {
        var speech = await _detector.DetectAsync(audio, pause, cancellationToken).ConfigureAwait(false);
        var samples = await _embedder.EmbedAsync(audio, speech, pause, cancellationToken).ConfigureAwait(false);
        return (Centre(samples), speech.Sum(range => range.Duration));
    }

    public void Dispose()
    {
        _embedder.Dispose();
        _detector.Dispose();
        _options.Dispose();
    }

    /// <summary>
    /// What all voices in a title share (recording, room, music) is taken away, leaving what tells them apart. On
    /// Charade this separated voices clearly better.
    /// </summary>
    internal static IReadOnlyList<VoiceSample> Centre(IReadOnlyList<VoiceSample> samples)
    {
        if (samples.Count == 0)
        {
            return samples;
        }

        var mean = new float[samples[0].Embedding.Length];
        foreach (var sample in samples)
        {
            VectorMath.AddScaled(mean, sample.Embedding, 1f / samples.Count);
        }

        return samples.Select(s =>
        {
            var centred = (float[])s.Embedding.Clone();
            VectorMath.AddScaled(centred, mean, -1);
            VectorMath.Normalize(centred);
            return s with { Embedding = centred };
        }).ToList();
    }
}
