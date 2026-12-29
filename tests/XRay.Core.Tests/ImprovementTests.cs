using System.Text;
using System.Text.Json;
using XRay.Core.Imaging;
using XRay.Core.Media;
using XRay.Core.Models;

namespace XRay.Core.Tests;

public class ImprovementTests
{
    private static readonly Improvement Names = new(1, "0.2.0", ImprovementNeeds.Names, "names");
    private static readonly Improvement Faces = new(2, "0.3.0", ImprovementNeeds.Faces, "faces");
    private static readonly Improvement Voices = new(3, "0.4.0", ImprovementNeeds.Voices, "voices");
    private static readonly Improvement Video = new(4, "0.5.0", ImprovementNeeds.Video, "video");
    private static readonly Improvement Frames = new(5, "0.6.0", ImprovementNeeds.Frames, "frames");

    [Fact]
    public void ShipsAListOfImprovementsWithRisingLevels()
    {
        Assert.NotEmpty(Improvements.All);
        Assert.Equal(Improvements.All.Select(i => i.Level), Enumerable.Range(1, Improvements.All.Count));
        Assert.All(Improvements.All, i => Assert.False(string.IsNullOrWhiteSpace(i.Summary)));
    }

    [Theory]
    [InlineData("""{"format":2,"improvements":[]}""")]
    [InlineData("""{"format":1,"improvements":null}""")]
    [InlineData("""{"format":1,"improvements":[null]}""")]
    [InlineData("""{"format":1,"improvements":[{"level":1,"needs":"Faces"}]}""")]
    public void RefusesAListItCantUse(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        Assert.Throws<JsonException>(() => Improvements.Parse(stream));
    }

    [Fact]
    public void LeavesAnUpToDateResultAlone()
        => Assert.Equal(TitleUpdate.Nothing, Plan([Names, Faces, Voices, Video], level: 4, voicesLevel: 4));

    [Fact]
    public void NamesTheSavedFacesAgainWhenThatIsEnough()
    {
        var update = Plan([Names], level: 0);

        Assert.Equal(FaceUpdate.Rename, update.Faces);
        Assert.True(update.IsAutomatic);
    }

    [Fact]
    public void GroupsTheFacesAgainFromKeptDataWhenTheResultHasNoSignatures()
        => Assert.Equal(FaceUpdate.Reconclude, Plan([Names], level: 0, canRename: false).Faces);

    [Fact]
    public void LooksAtKeptFramesAgainForNewModels()
    {
        Assert.Equal(FaceUpdate.Redetect, Plan([Frames], level: 0).Faces);
        Assert.True(Plan([Frames], level: 0).IsAutomatic);

        // Frames give back the analysis data too.
        Assert.Equal(FaceUpdate.Redetect, Plan([Faces], level: 0, hasKeptData: false).Faces);
    }

    [Fact]
    public void WaitsForTheAdminWhenTheVideoMustBeReadAgain()
    {
        Assert.Equal(FaceUpdate.AwaitingApproval, Plan([Faces], level: 0, hasKeptData: false, hasKeptFrames: false).Faces);
        Assert.Equal(FaceUpdate.AwaitingApproval, Plan([Frames], level: 0, hasKeptFrames: false).Faces);
        Assert.Equal(FaceUpdate.AwaitingApproval, Plan([Video], level: 0).Faces);
        Assert.False(Plan([Video], level: 0).IsAutomatic);
    }

    [Fact]
    public void ReadsTheVideoAgainOnceTheAdminAgreed()
    {
        Assert.Equal(FaceUpdate.Reanalyse, Plan([Video], level: 0, approvedLevel: 4).Faces);
        Assert.Equal(FaceUpdate.AwaitingApproval, Plan([Video], level: 0, approvedLevel: 3).Faces);
    }

    [Fact]
    public void CatchesUpWithEveryVersionSkippedInOnePass()
    {
        // From level 0 to 4: the video improvement decides, and covers the rest.
        var update = Plan([Names, Faces, Voices, Video], level: 0, voicesLevel: 0, approvedLevel: 4);

        Assert.Equal(FaceUpdate.Reanalyse, update.Faces);
        Assert.False(update.Relisten);
        Assert.Equal([1, 2, 3, 4], update.Pending.Select(i => i.Level));
    }

    [Fact]
    public void OnlyAppliesImprovementsNewerThanTheResult()
    {
        var update = Plan([Names, Faces], level: 1);

        Assert.Equal(FaceUpdate.Reconclude, update.Faces);
        Assert.Equal([2], update.Pending.Select(i => i.Level));
    }

    [Fact]
    public void ListensAgainOnlyToTitlesWithVoices()
    {
        Assert.True(Plan([Voices], level: 3, voicesLevel: 0).Relisten);
        Assert.Equal(TitleUpdate.Nothing, Plan([Voices], level: 3, voicesLevel: null));
        Assert.Equal(TitleUpdate.Nothing, Plan([Voices], level: 3, voicesLevel: 0, useVoices: false));
    }

    [Fact]
    public void ListensAgainWhileTheFacesWaitForTheAdmin()
    {
        var update = Plan([Voices, Video], level: 0, voicesLevel: 0);

        Assert.Equal(FaceUpdate.AwaitingApproval, update.Faces);
        Assert.True(update.Relisten);
    }

    [Fact]
    public void LeavesListeningToTheFacesUpdateWhenTheFacesChange()
        => Assert.False(Plan([Faces, Voices], level: 0, voicesLevel: 0).Relisten);

    [Fact]
    public void KnowsWhenAKeptLogReachesTheEnd()
    {
        static IReadOnlyList<WatchedFrame> Until(double time) => [new WatchedFrame(time, null!, [])];

        Assert.True(WatchLog.Covers(Until(5300), 5400));
        Assert.False(WatchLog.Covers(Until(2700), 5400));
        Assert.False(WatchLog.Covers([], 5400));
    }

    [Fact]
    public void KnowsWhenKeptFramesSpanTheTitle()
    {
        Assert.False(FrameStore.Covers([0, 2, 4, 5380], 5400)); // A gap of most of the film.
        Assert.True(FrameStore.Covers(Enumerable.Range(0, 2700).Select(i => i * 2.0).ToList(), 5400));
        Assert.False(FrameStore.Covers(Enumerable.Range(1000, 1700).Select(i => i * 2.0).ToList(), 5400));
        Assert.False(FrameStore.Covers([], 5400));
        Assert.False(FrameStore.Covers(Enumerable.Range(30, 30).Select(i => i * 2.0).ToList(), 120)); // Kept from halfway.
    }

    [Fact]
    public void DoesNotTakeAShortTitleStoppedEarlyForComplete()
    {
        var first = new WatchedFrame(0, new FrameLook([], []), []);
        Assert.False(WatchLog.Covers([first], 60));
        Assert.True(WatchLog.Covers([first, first with { Time = 56 }], 60));
    }

    [Fact]
    public void KeepsFramesThroughAStopAndDropsThoseOfAnotherFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "xray-frames-" + Guid.NewGuid().ToString("N"));
        var media = new MediaFingerprint(1000, DateTime.UnixEpoch);
        try
        {
            using (var store = FrameStore.Open(path, media))
            {
                foreach (var time in new[] { 0.0, 2, 4 })
                {
                    store.Add(new RgbFrame(64, 36, Enumerable.Repeat((byte)(time * 40), 64 * 36 * 3).ToArray(), time));
                }

                store.Add(new RgbFrame(64, 36, new byte[64 * 36 * 3], 2)); // Seen again after a stop: not kept twice.
            }

            // As if the server had died while writing the last frame.
            using (var file = File.OpenWrite(path))
            {
                file.SetLength(file.Length - 5);
            }

            using (var store = FrameStore.Open(path, media))
            {
                Assert.Equal([0.0, 2], store.Times);
                var frame = store.Read(after: 0).Single();
                Assert.Equal((64, 36, 2.0), (frame.Width, frame.Height, frame.Time));
                Assert.InRange(frame.Pixels[0], 70, 90);
            }

            using (var store = FrameStore.Open(path, media with { Size = 2000 }))
            {
                Assert.Empty(store.Times);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SummaryTellsWhetherFacesCanBeNamedAgain()
    {
        static XRaySummary Read(string clusters) => JsonSerializer.Deserialize<XRaySummary>(
            $$"""{"version":1,"preview":false,"generatedAt":"2026-12-01T00:00:00Z","media":{"size":1,"modifiedUtc":"2026-12-01T00:00:00Z"},"people":[],"clusters":{{clusters}}}""",
            XRayDocument.JsonOptions)!;

        Assert.True(Read("""[{"personId":1,"confidence":0.9,"signature":"AAAA"},{"confidence":0,"signature":"AAAA"}]""").CanRename);
        Assert.False(Read("""[{"personId":1,"confidence":0.9,"signature":"AAAA"},{"confidence":0}]""").CanRename);
        Assert.False(Read("""[{"personId":1,"confidence":0.9,"signature":null}]""").CanRename);
    }

    private static TitleUpdate Plan(
        IReadOnlyList<Improvement> improvements,
        int level,
        int? voicesLevel = null,
        bool canRename = true,
        bool hasKeptData = true,
        bool hasKeptFrames = true,
        int approvedLevel = 0,
        bool useVoices = true)
        => ImprovementPlanner.Plan(improvements, level, voicesLevel, canRename, hasKeptData, hasKeptFrames, approvedLevel, useVoices);
}
