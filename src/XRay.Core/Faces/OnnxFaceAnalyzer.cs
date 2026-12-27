using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.Extensions.Logging;
using XRay.Core.Imaging;

namespace XRay.Core.Faces;

/// <summary>Runs detection and embedding in this process, on the CPU or a GPU.</summary>
public sealed class OnnxFaceAnalyzer : IFaceAnalyzer
{
    private readonly SessionOptions _options;
    private readonly ScrfdDetector _detector;
    private readonly ArcFaceEmbedder _embedder;

    static OnnxFaceAnalyzer()
    {
        // ONNX Runtime reports usage to Microsoft unless told not to before it loads. On Linux and macOS .NET's own
        // method for setting variables is not seen by native libraries; on Windows it is. Windows builds up to 1.32 report through
        // Windows' event tracing instead and ignore the variable (see DisableTelemetryEvents below); later ones read it.
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            _ = SetVariable("ORT_DISABLE_TELEMETRY", "1", 1);
        }
        else
        {
            Environment.SetEnvironmentVariable("ORT_DISABLE_TELEMETRY", "1");
        }

        OrtEnv.Instance().DisableTelemetryEvents();
    }

    /// <summary>Does nothing but make sure telemetry is off, for other code about to use ONNX Runtime first.</summary>
    internal static void TurnOffTelemetry()
    {
    }

    /// <param name="models">Verified model files.</param>
    /// <param name="threads">Inference threads; 0 uses half the machine's cores.</param>
    public OnnxFaceAnalyzer(ModelPaths models, int threads = 0)
        : this(models, threads, null)
    {
    }

    /// <param name="addGpu">Adds the GPU's execution provider, or null for the CPU only.</param>
    private OnnxFaceAnalyzer(ModelPaths models, int threads, Action<SessionOptions>? addGpu, bool square = false)
    {
        _options = new SessionOptions
        {
            IntraOpNumThreads = threads > 0 ? threads : Math.Max(1, Environment.ProcessorCount / 2),

            // The detector declares square outputs, so every widescreen frame would log harmless warnings.
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };

        // Idle worker threads spin by default, which would burn CPU that playback needs.
        _options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        try
        {
            addGpu?.Invoke(_options);
            UsesGpu = addGpu is not null;
            _detector = new ScrfdDetector(models.Detector, _options) { Square = square };
            _embedder = new ArcFaceEmbedder(models.Embedder, _options);
        }
        catch
        {
            _detector?.Dispose();
            _options.Dispose();
            throw;
        }
    }

    public bool UsesGpu { get; }

    /// <summary>Faces narrower than this many pixels are too small to recognise and are dropped.</summary>
    public float MinFaceWidth { get; init; } = 28;

    /// <summary>
    /// Uses a GPU if the given execution provider library finds a working one, otherwise returns null. A faulty driver
    /// can crash the process, so anything that must stay up should use <see cref="GpuFaceAnalyzer"/>.
    /// </summary>
    public static OnnxFaceAnalyzer? TryCreateOnGpu(ModelPaths models, string providerLibrary, ILogger logger, int threads = 0)
    {
        OnnxFaceAnalyzer? analyzer = null;
        try
        {
            if (GpuProvider.FindDevice(providerLibrary) is { } device)
            {
                analyzer = new OnnxFaceAnalyzer(
                    models, threads, options => options.AppendExecutionProvider(OrtEnv.Instance(), [device], new Dictionary<string, string>()));
                analyzer.WarmUp();
                logger.LogInformation("Recognising faces on the GPU with {Provider}", device.EpName);
                return analyzer;
            }

            logger.LogWarning("No usable GPU found");
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or DllNotFoundException)
        {
            analyzer?.Dispose();
            logger.LogWarning(ex, "The GPU could not run the face models");
        }

        return null;
    }

    /// <summary>
    /// Uses the first NVIDIA card through ONNX Runtime's CUDA build, otherwise returns null. That build must be the
    /// ONNX Runtime loaded in this process, with CUDA's libraries on the loader's path, as xray-gpu arranges.
    /// </summary>
    public static OnnxFaceAnalyzer? TryCreateOnCuda(ModelPaths models, ILogger logger, int threads = 0)
    {
        OnnxFaceAnalyzer? analyzer = null;
        try
        {
            analyzer = new OnnxFaceAnalyzer(models, threads, options =>
            {
                using var cuda = new OrtCUDAProviderOptions();
                cuda.UpdateOptions(new Dictionary<string, string>
                {
                    ["device_id"] = "0",
                    // The exhaustive default tries every algorithm for each new frame size, which costs more than it
                    // saves on two small models.
                    ["cudnn_conv_algo_search"] = "HEURISTIC"
                });
                options.AppendExecutionProvider_CUDA(cuda);
            });
            analyzer.WarmUp();
            logger.LogInformation("Recognising faces on the GPU with CUDA");
            return analyzer;
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or DllNotFoundException or EntryPointNotFoundException)
        {
            analyzer?.Dispose();
            logger.LogWarning(ex, "The NVIDIA card could not run the face models");
            return null;
        }
    }

    /// <summary>
    /// Uses Apple's GPU and Neural Engine through CoreML, which ONNX Runtime's macOS build includes, otherwise returns
    /// null. Parts of the models CoreML cannot run stay on the CPU.
    /// </summary>
    /// <param name="cache">Where CoreML keeps the compiled models, so later starts are quick.</param>
    /// <param name="units">ALL, CPUAndGPU, CPUAndNeuralEngine or CPUOnly.</param>
    /// <param name="format">MLProgram or NeuralNetwork.</param>
    public static OnnxFaceAnalyzer? TryCreateOnCoreML(
        ModelPaths models, string? cache, ILogger logger, int threads = 0, string units = "ALL", string format = "MLProgram")
    {
        OnnxFaceAnalyzer? analyzer = null;
        try
        {
            var settings = new Dictionary<string, string> { ["MLComputeUnits"] = units, ["ModelFormat"] = format };
            if (cache is not null)
            {
                Directory.CreateDirectory(cache);
                settings["ModelCacheDirectory"] = cache;
            }

            analyzer = new OnnxFaceAnalyzer(models, threads, options => options.AppendExecutionProvider("CoreML", settings), square: true);
            analyzer.WarmUp();
            logger.LogInformation("Recognising faces on Apple's GPU and Neural Engine with CoreML ({Units}, {Format})", units, format);
            return analyzer;
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or DllNotFoundException or EntryPointNotFoundException)
        {
            analyzer?.Dispose();
            logger.LogWarning(ex, "CoreML could not run the face models, recognising faces on the CPU");
            return null;
        }
    }

    public Task<IReadOnlyList<DetectedFace>> AnalyzeAsync(RgbFrame frame, CancellationToken cancellationToken)
        => Task.Run(
            () =>
            {
                var faces = _detector.Detect(frame).Where(face => face.Box.Width >= MinFaceWidth).ToList();
                cancellationToken.ThrowIfCancellationRequested();
                return _embedder.Embed(frame, faces);
            },
            cancellationToken);

    [DllImport("libc", EntryPoint = "setenv")]
    private static extern int SetVariable([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int overwrite);

    /// <summary>Runs both models once, so a driver that loads but cannot compute is caught before a title starts.</summary>
    private void WarmUp()
    {
        // Wide, with two faces, as real frames are: CoreML only fails on shapes it was not given before.
        var frame = new RgbFrame(FaceAligner.Size * 2, FaceAligner.Size, new byte[FaceAligner.Size * FaceAligner.Size * 6], 0);
        _detector.Detect(frame);
        _embedder.Embed(frame, [
            new FaceCandidate(default, 0, [38, 52, 74, 52, 56, 72, 42, 92, 71, 92]),
            new FaceCandidate(default, 0, [150, 52, 186, 52, 168, 72, 154, 92, 183, 92])]);
    }

    public void Dispose()
    {
        _embedder.Dispose();
        _detector.Dispose();
        _options.Dispose();
    }
}
