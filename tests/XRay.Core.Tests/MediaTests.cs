using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using XRay.Core.Faces;
using XRay.Core.Imaging;
using XRay.Core.Media;
using XRay.Core.Models;

namespace XRay.Core.Tests;

public class MediaTests
{
    [Fact]
    public void Probe_CorrectsAnamorphicAndRotatedVideo()
    {
        var dvd = VideoInfo.Parse("""{"streams":[{"width":720,"height":576,"sample_aspect_ratio":"64:45"}],"format":{"duration":"10.5"}}""");
        var phone = VideoInfo.Parse("""{"streams":[{"width":1920,"height":1080,"side_data_list":[{"rotation":-90}]}],"format":{"duration":"3"}}""");

        Assert.Equal(new VideoInfo(10.5, 1024, 576), dvd);
        Assert.Equal(new VideoInfo(3, 1080, 1920), phone);
        Assert.Equal((1280, 720), new VideoInfo(1, 3840, 2160).FitWidth(1280));
    }

    [Fact]
    public void Spans_ShareOutTheWholeTitle()
        => Assert.Equal([new(0, 2), new(2, 5), new(5, 20)], XRayPipeline.Spans([1, 3, 7], 20));

    [Theory]
    [InlineData(24, FrameChoice.Keyframes, new[] { 0.0, 1, 2, 3, 4, 5, 6, 7, 8, 9 })]
    [InlineData(240, FrameChoice.Steady, new[] { 0.0, 2, 4, 6, 8 })]
    public async Task Reader_UsesKeyframesOnlyWhenThereAreEnough(int keyframeInterval, FrameChoice expected, double[] times)
    {
        using var video = await TestVideo.CreateAsync(10, keyframeInterval);
        var reader = new FrameReader(new FfmpegOptions());

        var choice = await reader.ChooseAsync(video.Path, 10, default);
        var all = await TimesAsync(reader, video.Path, choice, 0);
        var rest = await TimesAsync(reader, video.Path, choice, 4);

        Assert.Equal(expected, choice);
        Assert.Equal(times, all.Select(t => Math.Round(t, 1)));
        Assert.Equal(times.Where(t => t >= 4), rest.Select(t => Math.Round(t, 1)));
    }

    [Fact]
    public async Task Pipeline_CarriesOnWhereItStopped()
    {
        using var video = await TestVideo.CreateAsync(10, 24);
        var progress = video.Path + ".progress";
        try
        {
            var request = new AnalysisRequest(video.Path, [], [], progress);
            var stopped = new CountingAnalyzer { StopAfter = 4 };
            await Assert.ThrowsAsync<OperationCanceledException>(
                () => new XRayPipeline(stopped, new FfmpegOptions(), NullLogger.Instance).AnalyzeAsync(request, null, default));

            // As if the server had died halfway through writing the last frame.
            using (var file = File.OpenWrite(progress))
            {
                file.SetLength(file.Length - 100);
            }

            var resumed = new CountingAnalyzer();
            var document = await new XRayPipeline(resumed, new FfmpegOptions(), NullLogger.Instance).AnalyzeAsync(request, null, default);
            var whole = await new XRayPipeline(new CountingAnalyzer(), new FfmpegOptions(), NullLogger.Instance)
                .AnalyzeAsync(request with { ProgressPath = null }, null, default);

            Assert.Equal(7, resumed.Frames);
            Assert.Equal(whole.Clusters.Single().Appearances, document.Clusters.Single().Appearances);
            Assert.Equal(whole.Scenes, document.Scenes);

            // A different file must not inherit anything.
            File.SetLastWriteTimeUtc(video.Path, DateTime.UnixEpoch);
            var replaced = new CountingAnalyzer();
            await new XRayPipeline(replaced, new FfmpegOptions(), NullLogger.Instance).AnalyzeAsync(request, null, default);
            Assert.Equal(10, replaced.Frames);
        }
        finally
        {
            File.Delete(progress);
        }
    }

    [Fact]
    public void Thumbnails_AreCutFromTheirSheetsInOrder()
    {
        // Two sheets of 2 x 2 pictures, the last with one picture in it.
        var folder = Directory.CreateTempSubdirectory("xray-test").FullName;
        try
        {
            SKColor[] colours = [SKColors.Red, SKColors.Lime, SKColors.Blue, SKColors.White, SKColors.Black];
            var files = new List<string>();
            for (var sheet = 0; sheet < 2; sheet++)
            {
                using var bitmap = new SKBitmap(64, 36);
                for (var cell = 0; cell < 4 && (sheet * 4) + cell < colours.Length; cell++)
                {
                    bitmap.Erase(colours[(sheet * 4) + cell], SKRectI.Create(cell % 2 * 32, cell / 2 * 18, 32, 18));
                }

                files.Add(Path.Combine(folder, $"{sheet}.png"));
                using var stream = File.Create(files[^1]);
                bitmap.Encode(stream, SKEncodedImageFormat.Png, 100);
            }

            var frames = new ThumbnailSheets(files, 32, 18, 2, 2, 5, 10).Read().ToList();

            Assert.Equal([0, 10, 20, 30, 40], frames.Select(f => f.Time));
            var middle = ((18 * 64) + 32) * 3;
            Assert.Equal(colours, frames.Select(f => new SKColor(f.Pixels[middle], f.Pixels[middle + 1], f.Pixels[middle + 2])));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Pipeline_CarriesOnWithTheCpuWhenGpuDecodingFails()
    {
        using var video = await TestVideo.CreateAsync(4, 24);
        var analyzer = new CountingAnalyzer();
        var pipeline = new XRayPipeline(analyzer, new FfmpegOptions { VaapiDevice = "/nonexistent" }, NullLogger.Instance);

        await pipeline.AnalyzeAsync(new AnalysisRequest(video.Path, [], []), null, default);

        Assert.Equal(4, analyzer.Frames);
    }

    [Fact]
    public async Task Ffmpeg_ReportsUnreadableFiles()
        => await Assert.ThrowsAsync<InvalidDataException>(
            () => TimesAsync(new FrameReader(new FfmpegOptions()), "/nonexistent.mkv", FrameChoice.Keyframes, 0));

    [Fact]
    public void Aligner_RecoversRotationScaleAndShift()
    {
        // The template itself, scaled by 2, rotated 90 degrees and moved by (10, 20): x' = -2y + 10, y' = 2x + 20.
        float[] template = [38.2946f, 51.6963f, 73.5318f, 51.5014f, 56.0252f, 71.7366f, 41.5493f, 92.3655f, 70.7299f, 92.2041f];
        var moved = new float[10];
        for (var i = 0; i < 10; i += 2)
        {
            moved[i] = (-2 * template[i + 1]) + 10;
            moved[i + 1] = (2 * template[i]) + 20;
        }

        var (a, b, tx, ty) = FaceAligner.EstimateTemplateToImage(moved);

        Assert.Equal(0, a, 0.001);
        Assert.Equal(2, b, 0.001);
        Assert.Equal(10, tx, 0.01);
        Assert.Equal(20, ty, 0.01);
    }

    [Fact]
    public void Scenes_KeepBackAndForthViewsTogetherAndSplitWhereTheLookChanges()
    {
        // A conversation cutting red, green, red, green; then one cutting blue, white, blue, white.
        byte[][] colours = [[200, 20, 20], [20, 200, 20], [20, 20, 200], [230, 230, 230]];
        var views = Enumerable.Range(0, 16).Select(i => new TimeRange(i * 5, (i + 1) * 5)).ToList();
        var looks = views.Select((_, i) =>
        {
            var colour = colours[(i / 8 * 2) + (i % 2)];
            return FrameLook.Of(new RgbFrame(128, 72, Enumerable.Range(0, 128 * 72 * 3).Select(p => colour[p % 3]).ToArray()));
        }).ToList();

        Assert.Equal([new(0, 40), new(40, 80)], new SceneDetector().Detect(views, looks));
    }

    [Fact]
    public void Timeline_ListsPeopleFromWhenTheyAppearAndHidesUncertainOnes()
    {
        var document = new XRayDocument
        {
            GeneratedAt = default,
            Duration = 100,
            Media = new MediaFingerprint(1, default),
            People = [],
            Scenes = [new(0, 20), new(20, 40), new(40, 100)],
            Clusters =
            [
                new(0, 7, 0.9, 0.6, [], [new(0, 10), new(12, 20)]),
                new(1, 8, 0.9, 0.6, [], [new(15, 20), new(25, 30)]),
                new(2, 9, 0.1, 0.2, [], [new(0, 30)]),
                new(3, null, 0, 0, [], [new(0, 30)])
            ]
        };

        var segments = Timeline.Build(document, 0.4);

        Assert.Equal([(0, 15, "7"), (15, 20, "7,8"), (20, 40, "8")], segments.Select(s => (s.Start, s.End, string.Join(',', s.People))));
    }

    [Fact]
    public void Timeline_KeepsPeopleThroughCutawaysButNotLongAfterTheyLeave()
    {
        var document = new XRayDocument
        {
            GeneratedAt = default,
            Duration = 300,
            Media = new MediaFingerprint(1, default),
            People = [],
            Scenes = [new(0, 200), new(200, 300)],
            Clusters = [new(0, 7, 0.9, 0.6, [], [new(10, 20), new(60, 70), new(130, 140), new(190, 195)])]
        };

        var segments = Timeline.Build(document, 0.4);

        // Away for 40 s, then for 60 s, then for 50 s; the last hold stops where the scene does.
        Assert.Equal([(10, 85), (130, 155), (190, 200)], segments.Select(s => (s.Start, s.End)));
    }

    [Fact]
    public void Timeline_LeavesOutIntrosAndWhoeverIsOnlyInThem()
    {
        var document = new XRayDocument
        {
            GeneratedAt = default,
            Duration = 100,
            Media = new MediaFingerprint(1, default),
            People = [],
            Scenes = [new(0, 100)],
            Clusters =
            [
                new(0, 7, 0.9, 0.6, [], [new(0, 10), new(40, 50)]),
                new(1, 8, 0.9, 0.6, [], [new(22, 28)])
            ]
        };

        var segments = Timeline.Build(document, 0.4, [new(20, 30)]);

        Assert.Equal([(0, 20, "7"), (30, 65, "7")], segments.Select(s => (s.Start, s.End, string.Join(',', s.People))));
    }

    [Fact]
    public void Correction_RenamesOrHidesOneClusterAndSurvivesSaving()
    {
        var document = new XRayDocument
        {
            GeneratedAt = default,
            Duration = 100,
            Media = new MediaFingerprint(1, default),
            People = [],
            Scenes = [new(0, 100)],
            Clusters =
            [
                new(0, 7, 0.9, 0.6, [], [new(0, 100)]),
                new(1, 8, 0.9, 0.6, [], [new(0, 100)]),
                new(2, null, 0, 0, [], [new(0, 100)])
            ]
        };

        var json = JsonSerializer.Serialize(document.WithCorrection(1, null).WithCorrection(2, 9), XRayDocument.JsonOptions);
        var corrected = JsonSerializer.Deserialize<XRayDocument>(json, XRayDocument.JsonOptions)!;

        Assert.Equal([7, 9], Assert.Single(Timeline.Build(corrected, 0.4)).People);
        Assert.Equal([false, true, true], corrected.Clusters.Select(c => c.Corrected));
    }

    [Fact]
    public async Task Pictures_ShowTheFaceWithAMarginAndFailPastTheEnd()
    {
        using var video = await TestVideo.CreateAsync(2, 24);
        var pictures = new FramePictures(new FfmpegOptions());

        using var face = SKBitmap.Decode(await pictures.FaceAsync(video.Path, new XRayThumbnail(1, 0.25, 0.25, 0.25, 0.25), default));
        using var corner = SKBitmap.Decode(await pictures.FaceAsync(video.Path, new XRayThumbnail(1, 0.9, 0.9, 0.1, 0.1), default));

        // 128 x 72 of the 320 x 180 frame, scaled up.
        Assert.Equal((284, 160), (face.Width, face.Height));
        Assert.Equal(160, corner.Height);
        await Assert.ThrowsAsync<InvalidDataException>(() => pictures.FaceAsync(video.Path, new XRayThumbnail(50, 0, 0, 1, 1), default));
    }

    private static async Task<List<double>> TimesAsync(FrameReader reader, string path, FrameChoice choice, double start)
    {
        var times = new List<double>();
        await foreach (var frame in reader.ReadAsync(path, choice, start, 64, 36, default))
        {
            times.Add(frame.Time);
        }

        return times;
    }

    private sealed class TestVideo : IDisposable
    {
        public required string Path { get; init; }

        public static async Task<TestVideo> CreateAsync(int seconds, int keyframeInterval)
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"xray test {Guid.NewGuid():N}.mp4");
            using var process = Process.Start("ffmpeg", [
                "-v", "error", "-f", "lavfi", "-i", $"testsrc=s=320x180:r=24:d={seconds}",
                "-g", $"{keyframeInterval}", "-keyint_min", $"{keyframeInterval}", "-sc_threshold", "0", "-pix_fmt", "yuv420p", path]);
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
            return new TestVideo { Path = path };
        }

        public void Dispose() => File.Delete(Path);
    }

    /// <summary>Sees the same person in every frame.</summary>
    private sealed class CountingAnalyzer : IFaceAnalyzer
    {
        private static readonly float[] _identity = TestData.Identity(new Random(1));

        public bool UsesGpu => false;

        public int StopAfter { get; init; } = int.MaxValue;

        public int Frames { get; private set; }

        public void Dispose()
        {
        }

        public Task<IReadOnlyList<DetectedFace>> AnalyzeAsync(RgbFrame frame, CancellationToken cancellationToken)
            => Frames++ == StopAfter
                ? throw new OperationCanceledException()
                : Task.FromResult<IReadOnlyList<DetectedFace>>([TestData.Face(_identity)]);
    }
}
