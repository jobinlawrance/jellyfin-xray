using Microsoft.Extensions.Logging.Abstractions;
using XRay.Core.Faces;
using XRay.Core.Imaging;

namespace XRay.Core.Tests;

public sealed class GpuFaceAnalyzerTests : IDisposable
{
    private static readonly RgbFrame _frame = new(4, 2, Enumerable.Range(0, 24).Select(i => (byte)i).ToArray());
    private readonly string _folder = Directory.CreateTempSubdirectory("xray-gpu-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void FacesSurviveTheTripBetweenPrograms()
    {
        using var input = new MemoryStream();
        GpuProtocol.WriteFrame(input, _frame);
        GpuProtocol.WriteFrame(input, _frame);
        input.Position = 0;
        using var output = new MemoryStream();
        var analyzer = new FakeAnalyzer();
        GpuProtocol.Serve(input, output, analyzer);

        using var reader = new BinaryReader(new MemoryStream(output.ToArray()));
        GpuProtocol.ReadReady(reader);
        for (var i = 0; i < 2; i++)
        {
            var face = Assert.Single(GpuProtocol.ReadFaces(reader));
            Assert.Equal(FakeAnalyzer.Face.Box, face.Box);
            Assert.Equal(FakeAnalyzer.Face.Score, face.Score);
            Assert.Equal(FakeAnalyzer.Face.Quality, face.Quality);
            Assert.Equal(FakeAnalyzer.Face.Embedding, face.Embedding);
        }

        Assert.Equal(_frame.Pixels, analyzer.LastFrame!.Pixels);
        Assert.Equal(reader.BaseStream.Length, reader.BaseStream.Position);
    }

    [Theory]
    [InlineData("kill -ABRT $$")]
    [InlineData("echo 'not the protocol'")]
    [InlineData("printf YARX; head -c 10 > /dev/null; kill -SEGV $$")]
    public async Task CarriesOnWithoutTheGpuWhenTheProgramFails(string script)
    {
        var program = Path.Combine(_folder, "program");
        await File.WriteAllTextAsync(program, "#!/bin/sh\n" + script + "\n");
        await CheckFallsBackAsync(program);
    }

    [Fact]
    public Task CarriesOnWithoutTheGpuWhenTheProgramIsMissing() => CheckFallsBackAsync(Path.Combine(_folder, "missing"));

    [Fact]
    public async Task CancellingStopsTheProgramWhileItStarts()
    {
        var program = Path.Combine(_folder, "program");
        await File.WriteAllTextAsync(program, "#!/bin/sh\nexec sleep 60\n");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StartAsync(program, cancellation.Token)).WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static async Task CheckFallsBackAsync(string program)
    {
        using var analyzer = await StartAsync(program, CancellationToken.None);
        for (var i = 0; i < 2; i++)
        {
            Assert.Same(FakeAnalyzer.Face, Assert.Single(await analyzer.AnalyzeAsync(_frame, CancellationToken.None)));
        }

        Assert.False(analyzer.UsesGpu);
    }

    private static Task<GpuFaceAnalyzer> StartAsync(string program, CancellationToken cancellationToken)
        => GpuFaceAnalyzer.StartAsync(program, new ModelPaths("detector", "embedder"), "provider", () => new FakeAnalyzer(), NullLogger.Instance, cancellationToken);

    private sealed class FakeAnalyzer : IFaceAnalyzer
    {
        public static readonly DetectedFace Face = new(new FaceBox(1, 2, 3.5f, 4), 0.9f, [0.1f, -0.2f, 0.3f], 21.5f);

        public bool UsesGpu => false;

        public RgbFrame? LastFrame { get; private set; }

        public Task<IReadOnlyList<DetectedFace>> AnalyzeAsync(RgbFrame frame, CancellationToken cancellationToken)
        {
            LastFrame = frame;
            return Task.FromResult<IReadOnlyList<DetectedFace>>([Face]);
        }

        public void Dispose()
        {
        }
    }
}
