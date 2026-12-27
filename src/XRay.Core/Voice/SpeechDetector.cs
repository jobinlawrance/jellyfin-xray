using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using XRay.Core.Faces;
using XRay.Core.Media;

namespace XRay.Core.Voice;

/// <summary>Finds where people talk, with Silero VAD (v5 or later, MIT licence).</summary>
public sealed class SpeechDetector : IDisposable
{
    private const int Chunk = 512;
    private const int Context = 64;
    private const double ChunkSeconds = Chunk / (double)AudioReader.SampleRate;
    private readonly InferenceSession _session;

    public SpeechDetector(string modelPath, SessionOptions options)
    {
        OnnxFaceAnalyzer.TurnOffTelemetry();
        _session = new InferenceSession(modelPath, options);
    }

    /// <summary>Probability of speech above which a stretch starts.</summary>
    public float Threshold { get; init; } = 0.5f;

    /// <summary>Shortest speech kept, in seconds.</summary>
    public double MinSpeech { get; init; } = 0.25;

    /// <summary>Silence needed to end a stretch, in seconds.</summary>
    public double MinSilence { get; init; } = 0.3;

    /// <summary>Stretches of speech, in seconds.</summary>
    public IReadOnlyList<TimeRange> Detect(ReadOnlySpan<float> samples, CancellationToken cancellationToken = default)
    {
        var state = new DenseTensor<float>([2, 1, 128]);
        var rate = new DenseTensor<long>(new[] { (long)AudioReader.SampleRate }, []);
        var input = new DenseTensor<float>([1, Context + Chunk]);
        var buffer = input.Buffer.Span;
        var ranges = new List<TimeRange>();
        double? start = null;
        double lastSpeech = 0;
        var off = Threshold - 0.15f;
        for (var offset = 0; offset + Chunk <= samples.Length; offset += Chunk)
        {
            if ((offset & 0xFFFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            // Each chunk is fed with the end of the one before it.
            buffer[..Context].Clear();
            if (offset >= Context)
            {
                samples.Slice(offset - Context, Context).CopyTo(buffer);
            }

            samples.Slice(offset, Chunk).CopyTo(buffer[Context..]);
            using var results = _session.Run(
            [
                NamedOnnxValue.CreateFromTensor("input", input),
                NamedOnnxValue.CreateFromTensor("state", state),
                NamedOnnxValue.CreateFromTensor("sr", rate)
            ]);
            var probability = results.First(r => r.Name == "output").AsTensor<float>().GetValue(0);
            state = results.First(r => r.Name == "stateN").AsTensor<float>().ToDenseTensor();

            var time = offset / (double)AudioReader.SampleRate;
            if (probability >= Threshold)
            {
                start ??= time;
                lastSpeech = time + ChunkSeconds;
            }
            else if (start is { } began && probability < off && time - lastSpeech >= MinSilence)
            {
                if (lastSpeech - began >= MinSpeech)
                {
                    ranges.Add(new TimeRange(began, lastSpeech));
                }

                start = null;
            }
        }

        if (start is { } open && lastSpeech - open >= MinSpeech)
        {
            ranges.Add(new TimeRange(open, lastSpeech));
        }

        return ranges;
    }

    public void Dispose() => _session.Dispose();
}
