using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using XRay.Core.Faces;
using XRay.Core.Media;

namespace XRay.Core.Voice;

/// <summary>A short stretch of one voice.</summary>
/// <param name="Embedding">Unit-length voice fingerprint.</param>
public sealed record VoiceSample(TimeRange Time, float[] Embedding);

/// <summary>
/// Turns speech into voice fingerprints with a speaker-verification model taking 80 Kaldi filterbank features
/// (3D-Speaker's CAM++ or ERes2Net, WeSpeaker's ResNet).
/// </summary>
public sealed class VoiceEmbedder : IDisposable
{
    private readonly InferenceSession _session;
    private readonly string _input;
    private readonly Fbank _fbank = new();
    private readonly float _scale;

    public VoiceEmbedder(string modelPath, SessionOptions options)
    {
        OnnxFaceAnalyzer.TurnOffTelemetry();
        _session = new InferenceSession(modelPath, options);
        _input = _session.InputMetadata.Keys.First();

        // WeSpeaker's models were trained on 16-bit sample values, 3D-Speaker's on [-1, 1].
        _scale = _session.ModelMetadata.CustomMetadataMap.TryGetValue("normalize_samples", out var normalize) && normalize == "0" ? 32768f : 1f;
    }

    /// <summary>Length of each sample, in seconds.</summary>
    public double Window { get; init; } = 1.5;

    /// <summary>Time between sample starts, in seconds.</summary>
    public double Hop { get; init; } = 0.75;

    /// <summary>Shortest speech worth a fingerprint, in seconds.</summary>
    public double MinLength { get; init; } = 0.8;

    /// <param name="audio">16 kHz mono, 16-bit.</param>
    /// <param name="pause">Called after each stretch of speech with the time it took, to give way to others.</param>
    public async Task<IReadOnlyList<VoiceSample>> EmbedAsync(
        short[] audio,
        IReadOnlyList<TimeRange> speech,
        Func<TimeSpan, CancellationToken, Task>? pause = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<VoiceSample>();
        foreach (var range in speech)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            if (range.Duration < MinLength)
            {
                continue;
            }

            // Windows across the stretch, the last one ending where it does.
            var starts = new List<double>();
            for (var s = range.Start; s + Window <= range.End + 1e-9; s += Hop)
            {
                starts.Add(s);
            }

            if (starts.Count == 0 || starts[^1] + Window < range.End - (Hop / 2))
            {
                starts.Add(Math.Max(range.Start, range.End - Window));
            }

            foreach (var start in starts)
            {
                var window = new TimeRange(start, Math.Min(range.End, start + Window));
                var first = (int)(window.Start * AudioReader.SampleRate);
                var count = Math.Min(audio.Length - first, (int)(window.Duration * AudioReader.SampleRate));
                if (count <= 0)
                {
                    continue;
                }

                var samples = new float[count];
                AudioReader.ToFloat(audio.AsSpan(first, count), samples);
                results.Add(new VoiceSample(window, EmbedOne(samples)));
            }

            if (pause is not null)
            {
                await pause(System.Diagnostics.Stopwatch.GetElapsedTime(started), cancellationToken).ConfigureAwait(false);
            }
        }

        return results;
    }

    public float[] EmbedOne(ReadOnlySpan<float> samples)
    {
        float[] features;
        if (_scale == 1f)
        {
            features = _fbank.Compute(samples);
        }
        else
        {
            var scaled = new float[samples.Length];
            for (var i = 0; i < scaled.Length; i++)
            {
                scaled[i] = samples[i] * _scale;
            }

            features = _fbank.Compute(scaled);
        }

        var frames = features.Length / _fbank.Bins;
        var tensor = new DenseTensor<float>(features, [1, frames, _fbank.Bins]);
        using var output = _session.Run([NamedOnnxValue.CreateFromTensor(_input, tensor)]);
        var embedding = output[0].AsTensor<float>().ToArray();
        VectorMath.Normalize(embedding);
        return embedding;
    }

    public void Dispose() => _session.Dispose();
}
