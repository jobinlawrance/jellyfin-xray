namespace XRay.Core.Media;

/// <summary>The GPUs Linux offers for decoding and computing.</summary>
public static class RenderNodes
{
    private const string Intel = "0x8086";

    /// <summary>Paths such as <c>/dev/dri/renderD128</c>, in order.</summary>
    public static IReadOnlyList<string> All(string devices = "/dev/dri")
        => Directory.Exists(devices) ? Directory.GetFiles(devices, "renderD*").Order(StringComparer.Ordinal).ToList() : [];

    /// <summary>
    /// Whether any GPU is Intel's, not just the one used for decoding: a machine may decode on another make and still
    /// recognise faces on Intel's. One whose make cannot be read counts, so that it is tried rather than ignored.
    /// </summary>
    public static bool AnyMayBeIntel(string devices = "/dev/dri", string details = "/sys/class/drm")
        => All(devices).Any(node => Vendor(Path.Combine(details, Path.GetFileName(node), "device", "vendor")) is null or Intel);

    private static string? Vendor(string path)
    {
        try
        {
            return File.ReadAllText(path).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
