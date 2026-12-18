using Microsoft.ML.OnnxRuntime;
using XRay.Core.Imaging;

namespace XRay.Core.Faces;

/// <summary>Runs detection and embedding in this process on the CPU.</summary>
public sealed class OnnxFaceAnalyzer : IFaceAnalyzer, IDisposable
{
    private readonly SessionOptions _options;
    private readonly ScrfdDetector _detector;
    private readonly ArcFaceEmbedder _embedder;

    /// <param name="models">Verified model files.</param>
    /// <param name="threads">Inference threads; 0 uses half the machine's cores.</param>
    public OnnxFaceAnalyzer(ModelPaths models, int threads = 0)
    {
        _options = new SessionOptions
        {
            IntraOpNumThreads = threads > 0 ? threads : Math.Max(1, Environment.ProcessorCount / 2),

            // The detector declares square outputs, so every widescreen frame would log harmless warnings.
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };

        // Idle worker threads spin by default, which would burn CPU that playback needs.
        _options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        _detector = new ScrfdDetector(models.Detector, _options);
        _embedder = new ArcFaceEmbedder(models.Embedder, _options);
    }

    /// <summary>Faces narrower than this many pixels are too small to recognise and are dropped.</summary>
    public float MinFaceWidth { get; init; } = 28;

    public Task<IReadOnlyList<DetectedFace>> AnalyzeAsync(RgbFrame frame, CancellationToken cancellationToken)
        => Task.Run(
            () =>
            {
                var faces = _detector.Detect(frame).Where(face => face.Box.Width >= MinFaceWidth).ToList();
                cancellationToken.ThrowIfCancellationRequested();
                return _embedder.Embed(frame, faces);
            },
            cancellationToken);

    public void Dispose()
    {
        _embedder.Dispose();
        _detector.Dispose();
        _options.Dispose();
    }
}
