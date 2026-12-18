using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using XRay.Core.Faces;
using XRay.Core.Imaging;
using XRay.Core.Media;
using XRay.Core.Models;

namespace XRay.Core.Tests;

public class MediaTests
{
    [Fact]
    public void Shots_IgnoreFlashesAndCoverTheWholeTitle()
    {
        var shots = new ShotDetector(new FfmpegOptions()).ToShots([0.1, 5, 5.2, 9, 19.9], 20);

        Assert.Equal([new(0, 5), new(5, 9), new(9, 20)], shots);
    }

    [Fact]
    public void Cuts_IncludeWeakOnesInDarkScenesButNotFastMovement()
    {
        // Still and dark with one weak cut at frame 10; constant movement from 20, with a similar jump at 30.
        var frames = Enumerable.Range(0, 60)
            .Select(i => new ShotDetector.FrameChange(i, i == 10 ? 5.5 : i == 30 ? 9 : i is >= 20 and < 40 ? 4.5 : 0.3, i is 10 or 30 ? 5 : i == 50 ? 25 : 0.2))
            .ToList();

        Assert.Equal([10.0, 50.0], new ShotDetector(new FfmpegOptions()).FindCuts(frames));
    }

    [Fact]
    public void Plan_SamplesEveryShotInsideItsBoundsAndSkipsRanges()
    {
        List<TimeRange> shots = [new(0, 0.5), new(0.5, 10), new(10, 40), new(40, 41)];

        var points = SamplePlan.Create(shots, skip: [new(10, 40)]).Points;

        Assert.Equal([0, 1, 3], points.Select(p => p.ShotIndex).Distinct());
        Assert.All(points, p => Assert.True(shots[p.ShotIndex].Contains(p.Time)));
        Assert.Equal(points.Select(p => p.GridIndex).Distinct().Order(), points.Select(p => p.GridIndex));
        Assert.Equal(5, points.Count(p => p.ShotIndex == 1));
    }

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
    public async Task Ffmpeg_FindsCutsAndReturnsExactlyThePlannedFrames()
    {
        // Red for 3 s, green for 4 s, blue for 3 s.
        var path = Path.Combine(Path.GetTempPath(), $"xray test {Guid.NewGuid():N}.mp4");
        try
        {
            using (var process = Process.Start("ffmpeg", [
                "-v", "error", "-f", "lavfi", "-i", "color=red:s=320x180:r=24:d=3", "-f", "lavfi", "-i", "color=lime:s=320x180:r=24:d=4",
                "-f", "lavfi", "-i", "color=blue:s=320x180:r=24:d=3", "-filter_complex", "[0][1][2]concat=n=3", "-pix_fmt", "yuv420p", path]))
            {
                await process.WaitForExitAsync();
                Assert.Equal(0, process.ExitCode);
            }

            var options = new FfmpegOptions();
            var video = await VideoInfo.ProbeAsync(options, path, default);
            var shots = await new ShotDetector(options).DetectAsync(path, video.Duration, null, default);
            var plan = SamplePlan.Create(shots, interval: 1);
            var channels = new List<int>();
            await foreach (var (point, frame) in new FrameSampler(options).ReadAsync(path, plan, 64, 36, default))
            {
                var pixel = frame.Pixels.AsSpan(0, 3).ToArray();
                Assert.Equal(point.ShotIndex, Array.IndexOf(pixel, pixel.Max()));
                channels.Add(point.ShotIndex);
            }

            Assert.Equal(3, shots.Count);
            Assert.Equal(3, shots[0].End, 0.05);
            Assert.Equal(7, shots[1].End, 0.05);
            Assert.Equal([0, 0, 0, 1, 1, 1, 1, 2, 2, 2], channels);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Pipeline_StartsAgainOnTheCpuWhenGpuDecodingFails()
    {
        var path = Path.Combine(Path.GetTempPath(), $"xray test {Guid.NewGuid():N}.mp4");
        try
        {
            using (var process = Process.Start("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "testsrc=s=320x180:r=24:d=4", "-pix_fmt", "yuv420p", path]))
            {
                await process.WaitForExitAsync();
                Assert.Equal(0, process.ExitCode);
            }

            var analyzer = new CountingAnalyzer();
            var pipeline = new XRayPipeline(analyzer, new FfmpegOptions { VaapiDevice = "/nonexistent" }, NullLogger.Instance);

            await pipeline.AnalyzeAsync(new AnalysisRequest(path, [], []), null, default);

            Assert.Equal(2, analyzer.Frames);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Ffmpeg_ReportsUnreadableFiles()
        => await Assert.ThrowsAsync<InvalidDataException>(
            () => new ShotDetector(new FfmpegOptions()).DetectAsync("/nonexistent.mkv", 10, null, default));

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
    public void Scenes_KeepBackAndForthShotsTogetherAndSplitWhereTheLookChanges()
    {
        // A conversation cutting red, green, red, green; then one cutting blue, white, blue, white.
        byte[][] colours = [[200, 20, 20], [20, 200, 20], [20, 20, 200], [230, 230, 230]];
        var detector = new SceneDetector();
        var shots = Enumerable.Range(0, 16).Select(i => new TimeRange(i * 5, (i + 1) * 5)).ToList();
        for (var i = 0; i < shots.Count; i++)
        {
            var colour = colours[(i / 8 * 2) + (i % 2)];
            detector.Add(i, new RgbFrame(128, 72, Enumerable.Range(0, 128 * 72 * 3).Select(p => colour[p % 3]).ToArray()));
        }

        Assert.Equal([new(0, 40), new(40, 80)], detector.Detect(shots));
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

    private sealed class CountingAnalyzer : IFaceAnalyzer
    {
        public bool UsesGpu => false;

        public void Dispose()
        {
        }

        public int Frames { get; private set; }

        public Task<IReadOnlyList<DetectedFace>> AnalyzeAsync(RgbFrame frame, CancellationToken cancellationToken)
        {
            Frames++;
            return Task.FromResult<IReadOnlyList<DetectedFace>>([]);
        }
    }
}
