using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using XRay.Core.Faces;

// Recognises faces on the GPU for GpuFaceAnalyzer, which starts this program and talks to it over stdin and stdout.
if (args.Length != 3)
{
    Console.Error.WriteLine("Started by the X-Ray plugin: xray-gpu <detector> <embedder> <provider library>");
    return 2;
}

// Drivers may print to stdout, which would corrupt the replies. Keep the real one and point theirs at stderr.
var replies = Native.Duplicate(1);
if (replies < 0 || Native.Replace(2, 1) < 0)
{
    Console.Error.WriteLine("Could not set up the output.");
    return 1;
}

try
{
    using var analyzer = OnnxFaceAnalyzer.TryCreateOnGpu(new ModelPaths(args[0], args[1]), args[2], NullLogger.Instance);
    if (analyzer is null)
    {
        Console.Error.WriteLine("No usable GPU found.");
        return 1;
    }

    using var output = new FileStream(new SafeFileHandle(replies, ownsHandle: true), FileAccess.Write);
    using var input = Console.OpenStandardInput();
    GpuProtocol.Serve(input, output, analyzer);
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

internal static class Native
{
    [DllImport("libc", EntryPoint = "dup", SetLastError = true)]
    public static extern int Duplicate(int descriptor);

    [DllImport("libc", EntryPoint = "dup2", SetLastError = true)]
    public static extern int Replace(int source, int target);
}
