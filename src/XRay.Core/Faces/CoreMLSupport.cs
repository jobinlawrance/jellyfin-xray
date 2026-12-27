using System.Runtime.InteropServices;

namespace XRay.Core.Faces;

/// <summary>Where Apple's GPU and Neural Engine can recognise faces through CoreML.</summary>
public static class CoreMLSupport
{
    /// <summary>A Mac with Apple silicon: ONNX Runtime's macOS build, which X-Ray downloads there, includes CoreML.</summary>
    public static bool IsSupported => OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
}
