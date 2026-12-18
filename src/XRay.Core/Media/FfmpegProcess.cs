using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace XRay.Core.Media;

/// <summary>Runs ffmpeg/ffprobe at low priority, and guarantees the process is gone when disposed.</summary>
internal sealed class FfmpegProcess : IAsyncDisposable
{
    private const int MaxErrorLength = 4000;
    private readonly Process _process;
    private readonly Task<string> _errors;

    private FfmpegProcess(Process process)
    {
        _process = process;
        _errors = ReadTailAsync(process.StandardError);
    }

    public StreamReader Text => _process.StandardOutput;

    public Stream Binary => _process.StandardOutput.BaseStream;

    public static FfmpegProcess Start(string path, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {path}.");
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // Not permitted, or already exited. Priority is only a courtesy to playback.
        }

        return new FfmpegProcess(process);
    }

    /// <summary>Arguments shared by every decode of the main video stream.</summary>
    public static List<string> DecodeArguments(FfmpegOptions options, string mediaPath)
    {
        List<string> arguments = ["-hide_banner", "-nostdin", "-v", "error"];
        if (options.VaapiDevice is { } device)
        {
            arguments.AddRange(["-hwaccel", "vaapi", "-hwaccel_device", device, "-hwaccel_output_format", "vaapi"]);
        }

        arguments.AddRange(["-threads", options.Threads.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

        // The file: prefix stops a media name containing a colon being read as a protocol.
        // Capital V skips attached pictures such as cover art.
        arguments.AddRange(["-i", "file:" + mediaPath, "-map", "0:V:0", "-an", "-sn", "-dn"]);
        return arguments;
    }

    public async Task EnsureSuccessAsync(CancellationToken cancellationToken)
    {
        await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (_process.ExitCode != 0)
        {
            var errors = await _errors.ConfigureAwait(false);
            throw new InvalidDataException($"{_process.StartInfo.FileName} exited with code {_process.ExitCode}: {errors.Trim()}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Exited between the check and the kill.
            }

            await _process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        _process.Dispose();
    }

    /// <summary>Drains stderr so ffmpeg never blocks on it, keeping only the end.</summary>
    private static async Task<string> ReadTailAsync(StreamReader reader)
    {
        var tail = new StringBuilder();
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            tail.AppendLine(line);
            if (tail.Length > MaxErrorLength)
            {
                tail.Remove(0, tail.Length - MaxErrorLength);
            }
        }

        return tail.ToString();
    }
}
