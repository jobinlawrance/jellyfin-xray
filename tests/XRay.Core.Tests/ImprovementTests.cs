using System.Text;
using System.Text.Json;
using XRay.Core.Models;

namespace XRay.Core.Tests;

public class ImprovementTests
{
    private static readonly Improvement Names = new(1, "0.2.0", ImprovementNeeds.Names, "names");
    private static readonly Improvement Faces = new(2, "0.3.0", ImprovementNeeds.Faces, "faces");
    private static readonly Improvement Voices = new(3, "0.4.0", ImprovementNeeds.Voices, "voices");
    private static readonly Improvement Video = new(4, "0.5.0", ImprovementNeeds.Video, "video");

    [Fact]
    public void ShipsAListOfImprovementsWithRisingLevels()
    {
        Assert.NotEmpty(Improvements.All);
        Assert.Equal(Improvements.All.Select(i => i.Level), Enumerable.Range(1, Improvements.All.Count));
        Assert.All(Improvements.All, i => Assert.False(string.IsNullOrWhiteSpace(i.Summary)));
    }

    [Fact]
    public void RefusesAListInAnUnknownFormat()
        => Assert.Throws<JsonException>(() => Improvements.Parse(new MemoryStream(Encoding.UTF8.GetBytes("""{"format":2,"improvements":[]}"""))));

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
    public void WaitsForTheAdminWhenTheVideoMustBeReadAgain()
    {
        Assert.Equal(FaceUpdate.AwaitingApproval, Plan([Faces], level: 0, hasKeptData: false).Faces);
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

    private static TitleUpdate Plan(
        IReadOnlyList<Improvement> improvements,
        int level,
        int? voicesLevel = null,
        bool canRename = true,
        bool hasKeptData = true,
        int approvedLevel = 0,
        bool useVoices = true)
        => ImprovementPlanner.Plan(improvements, level, voicesLevel, canRename, hasKeptData, approvedLevel, useVoices);
}
