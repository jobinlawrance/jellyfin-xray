using System.Diagnostics;
using Microsoft.Extensions.Logging;
using XRay.Core.Imaging;

namespace XRay.Core.Faces;

/// <summary>
/// Recognises faces on the GPU in a separate program. GPU drivers can crash the process they are loaded into: Intel's
/// does so in Jellyfin's Docker image, which replaces the memory allocator. If the program fails at any point, the
/// work carries on with the fallback.
/// </summary>
public sealed class GpuFaceAnalyzer : IFaceAnalyzer
{
    // The first start compiles the models for the GPU, which is slow on small ones.
    private static readonly TimeSpan _startLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _frameLimit = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _exitLimit = TimeSpan.FromSeconds(5);

    private readonly Func<IFaceAnalyzer> _createFallback;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Lock _messageLock = new();
    private string _lastMessage = string.Empty;
    private Process? _process;
    private BinaryReader? _replies;
    private IFaceAnalyzer? _fallback;

    private GpuFaceAnalyzer(Func<IFaceAnalyzer> createFallback, ILogger logger)
    {
        _createFallback = createFallback;
        _logger = logger;
    }

    public bool UsesGpu => _fallback is null;

    /// <param name="program">Path of xray-gpu.</param>
    /// <param name="models">Verified model files.</param>
    /// <param name="providerLibrary">The GPU's ONNX Runtime execution provider.</param>
    /// <param name="createFallback">Makes the analyzer to use if the GPU cannot be used.</param>
    /// <param name="logger">Told which of the two is in use.</param>
    /// <param name="cancellationToken">Stops the program while it starts.</param>
    public static async Task<GpuFaceAnalyzer> StartAsync(
        string program,
        ModelPaths models,
        string providerLibrary,
        Func<IFaceAnalyzer> createFallback,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var analyzer = new GpuFaceAnalyzer(createFallback, logger);
        try
        {
            await Task.Run(() => analyzer.Start(program, [models.Detector, models.Embedder, providerLibrary], cancellationToken), CancellationToken.None).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return analyzer;
        }
        catch
        {
            analyzer.Dispose();
            throw;
        }
    }

    public async Task<IReadOnlyList<DetectedFace>> AnalyzeAsync(RgbFrame frame, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_fallback is null)
            {
                // Never abandoned halfway, as the next frame would then read this one's reply.
                var faces = await Task.Run(() => Ask(frame), CancellationToken.None).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (faces is not null)
                {
                    return faces;
                }
            }

            return await _fallback!.AnalyzeAsync(frame, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
        }
    }

    public void Dispose()
    {
        StopProgram();
        _fallback?.Dispose();
        _turn.Dispose();
    }

    private static bool IsProgramFailure(Exception ex)
        => ex is IOException or InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException;

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }

    private void Start(string program, string[] arguments, CancellationToken cancellationToken)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                // Unpacking the plugin does not always keep this.
                File.SetUnixFileMode(program, File.GetUnixFileMode(program) | UnixFileMode.UserExecute);
            }

            var info = new ProcessStartInfo(program, arguments)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };

            // The point of the separate program: the driver crashes with the allocator Jellyfin's Docker image preloads.
            info.Environment.Remove("LD_PRELOAD");
            var process = new Process { StartInfo = info };
            process.ErrorDataReceived += (_, line) =>
            {
                // ONNX Runtime's own warnings are never why the program stopped.
                if (!string.IsNullOrWhiteSpace(line.Data) && !line.Data.Contains("[W:onnxruntime", StringComparison.Ordinal))
                {
                    lock (_messageLock)
                    {
                        _lastMessage = line.Data;
                    }
                }
            };
            process.Start();
            _process = process;
            process.BeginErrorReadLine();
            _replies = new BinaryReader(new BufferedStream(process.StandardOutput.BaseStream));

            using var stopping = cancellationToken.Register(() => Kill(process));
            using var limit = new Timer(_ => Kill(process), null, _startLimit, Timeout.InfiniteTimeSpan);
            GpuProtocol.ReadReady(_replies);
            _logger.LogInformation("Recognising faces on the GPU");
        }
        catch (Exception ex) when (IsProgramFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            FallBack(ex);
        }
    }

    /// <summary>Returns null, with the fallback ready, if the program failed.</summary>
    private IReadOnlyList<DetectedFace>? Ask(RgbFrame frame)
    {
        var process = _process!;
        try
        {
            using var limit = new Timer(_ => Kill(process), null, _frameLimit, Timeout.InfiniteTimeSpan);
            GpuProtocol.WriteFrame(process.StandardInput.BaseStream, frame);
            return GpuProtocol.ReadFaces(_replies!);
        }
        catch (Exception ex) when (IsProgramFailure(ex))
        {
            FallBack(ex);
            return null;
        }
    }

    private void FallBack(Exception reason)
    {
        var exit = StopProgram();
        string message;
        lock (_messageLock)
        {
            message = _lastMessage.Length > 0 ? _lastMessage : reason.Message;
        }

        _logger.LogWarning("The GPU could not be used, recognising faces on the CPU: {Reason} (exit code {Code})", message, exit);
        _fallback = _createFallback();
    }

    private int? StopProgram()
    {
        if (_process is not { } process)
        {
            return null;
        }

        _process = null;
        try
        {
            // It exits by itself once its input closes.
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // It is already gone.
        }

        if (!process.WaitForExit(_exitLimit))
        {
            Kill(process);
        }

        process.WaitForExit();
        var code = process.ExitCode;
        _replies?.Dispose();
        process.Dispose();
        return code;
    }
}
