using XRay.Core.Media;

namespace XRay.Core.Tests;

public sealed class RenderNodesTests : IDisposable
{
    private const string Intel = "0x8086";
    private const string Nvidia = "0x10de";
    private const string Amd = "0x1002";

    private readonly string _folder = Directory.CreateTempSubdirectory("xray-dri-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(true, Intel)]
    [InlineData(false, Nvidia)]
    [InlineData(false, Amd)]
    [InlineData(false, Amd, Nvidia)]
    [InlineData(true, Nvidia, Intel)]
    [InlineData(true, null)]
    [InlineData(false)]
    public void IntelGpusAreToldApart(bool expected, params string?[]? vendors)
    {
        var devices = Directory.CreateDirectory(Path.Combine(_folder, "dri")).FullName;
        var details = Path.Combine(_folder, "drm");
        File.WriteAllText(Path.Combine(devices, "card0"), string.Empty);
        vendors ??= [null];
        for (var i = 0; i < vendors.Length; i++)
        {
            var name = $"renderD{128 + i}";
            File.WriteAllText(Path.Combine(devices, name), string.Empty);
            if (vendors[i] is { } vendor)
            {
                var device = Directory.CreateDirectory(Path.Combine(details, name, "device")).FullName;
                File.WriteAllText(Path.Combine(device, "vendor"), vendor + "\n");
            }
        }

        Assert.Equal(vendors.Length, RenderNodes.All(devices).Count);
        Assert.Equal(expected, RenderNodes.AnyMayBeIntel(devices, details));
    }

    [Fact]
    public void NoGpuFolderMeansNoGpu()
    {
        Assert.Empty(RenderNodes.All(Path.Combine(_folder, "missing")));
        Assert.False(RenderNodes.AnyMayBeIntel(Path.Combine(_folder, "missing"), _folder));
    }
}
