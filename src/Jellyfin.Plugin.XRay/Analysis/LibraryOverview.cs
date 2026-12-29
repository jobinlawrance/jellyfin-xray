using MediaBrowser.Controller.Library;
using XRay.Core.Models;
using XRay.Core.Selection;

namespace Jellyfin.Plugin.XRay.Analysis;

public enum TitleState
{
    Waiting,

    /// <summary>Has a rough result made from trickplay images.</summary>
    Preview,
    Analysed
}

/// <summary>One title in the chosen libraries, and how far its analysis is.</summary>
/// <param name="Started">The full analysis has begun and will carry on from where it stopped.</param>
/// <param name="AnalysedUtc">When the saved result was made.</param>
/// <param name="ReadOnlyMedia">The result could not be saved next to the media.</param>
/// <param name="Mode">What the admin's rules say: Full unless a tag or genre rule leaves it out or analyses only its voices.</param>
/// <param name="Rule">The rule that decided, such as <c>tag "animated"</c>; null for Full.</param>
/// <param name="Named">How many different people viewers see named; null until there is a result.</param>
public sealed record TitleOverview(
    Guid Id,
    string Title,
    TitleState State,
    bool Started,
    DateTime? AnalysedUtc,
    bool ReadOnlyMedia,
    TitleMode Mode = TitleMode.Full,
    string? Rule = null,
    int? Named = null,
    TitleVoices? Voices = null);

/// <summary>What voice matching (beta) made of a title.</summary>
/// <param name="People">Whose voices were learned.</param>
/// <param name="Speech">Seconds of speech found.</param>
/// <param name="Named">Seconds of it said by someone recognised.</param>
public sealed record TitleVoices(int People, double Speech, double Named);

/// <summary>An improvement, and how many analysed titles it would reach.</summary>
/// <param name="Automatic">
/// Titles it reaches without reading their video again: at the next run, or for a newer version, after updating.
/// </param>
/// <param name="AwaitingApproval">Titles whose video must be read again first, which waits for the admin.</param>
/// <param name="Queued">Titles whose video the admin agreed to have read again, waiting for or under analysis.</param>
public sealed record PendingImprovement(int Level, string Since, ImprovementNeeds Needs, string Summary, int Automatic, int AwaitingApproval, int Queued);

/// <summary>What improvements this version and newer ones bring to titles already analysed.</summary>
/// <param name="Level">This version's level.</param>
/// <param name="ApprovedLevel">The admin agreed to read the video again for improvements up to this level.</param>
/// <param name="KeptTitles">Titles whose analysis data is kept.</param>
/// <param name="KeptBytes">The space it takes.</param>
/// <param name="KeptFrameTitles">Titles whose frames are kept.</param>
/// <param name="KeptFrameBytes">The space they take.</param>
/// <param name="Installed">This version's improvements that some titles still lack.</param>
/// <param name="Newer">Improvements in newer versions, from the latest release.</param>
public sealed record ImprovementsReport(
    int Level,
    int ApprovedLevel,
    int KeptTitles,
    long KeptBytes,
    int KeptFrameTitles,
    long KeptFrameBytes,
    IReadOnlyList<PendingImprovement> Installed,
    IReadOnlyList<PendingImprovement> Newer);

/// <summary>Says which titles in the chosen libraries have X-Ray data, going by what is saved.</summary>
public class LibraryOverview(AnalysisQueue queue, ResultStore store, ILibraryManager libraryManager, ImprovementFeed feed)
{
    /// <summary>Counts, for each improvement, the analysed titles it would reach and how.</summary>
    public async Task<ImprovementsReport> GetImprovementsAsync(CancellationToken cancellationToken)
    {
        var settings = Plugin.Settings;
        var newer = await feed.NewerAsync(cancellationToken).ConfigureAwait(false);
        var all = Improvements.All.Concat(newer).ToList();
        var automatic = new Dictionary<int, int>();
        var waiting = new Dictionary<int, int>();
        var queued = new Dictionary<int, int>();
        var rules = settings.Rules();
        foreach (var item in queue.Titles(settings.LibraryIds))
        {
            if (queue.Decide(item, rules).Mode != TitleMode.Full
                || await store.SummarizeAsync(item, cancellationToken).ConfigureAwait(false) is not { Preview: false } result)
            {
                continue;
            }

            var update = ImprovementPlanner.Plan(
                all,
                result.Level,
                result.Voices?.Level,
                result.CanRename,
                store.HasKeptData(item),
                store.HasKeptFrames(item),
                settings.ApprovedLevel,
                settings.UseVoices);
            foreach (var improvement in update.Pending)
            {
                var counts = improvement.Needs == ImprovementNeeds.Voices ? automatic
                    : update.Faces == FaceUpdate.AwaitingApproval ? waiting
                    : update.Faces == FaceUpdate.Reanalyse ? queued
                    : automatic;
                counts[improvement.Level] = counts.GetValueOrDefault(improvement.Level) + 1;
            }
        }

        var kept = store.KeptData();
        return new ImprovementsReport(
            Improvements.Current,
            settings.ApprovedLevel,
            kept.DataTitles,
            kept.DataBytes,
            kept.FrameTitles,
            kept.FrameBytes,
            Describe(Improvements.All).Where(p => p.Automatic + p.AwaitingApproval + p.Queued > 0).ToList(),
            Describe(newer).ToList());

        IEnumerable<PendingImprovement> Describe(IEnumerable<Improvement> improvements) => improvements.Select(i => new PendingImprovement(
            i.Level,
            i.Since,
            i.Needs,
            i.Summary,
            automatic.GetValueOrDefault(i.Level),
            waiting.GetValueOrDefault(i.Level),
            queued.GetValueOrDefault(i.Level)));
    }

    /// <summary>Returns every title in the order they are analysed.</summary>
    public async Task<IReadOnlyList<TitleOverview>> GetAsync(CancellationToken cancellationToken)
    {
        var titles = new List<TitleOverview>();
        var settings = Plugin.Settings;
        var rules = settings.Rules();
        foreach (var item in queue.Titles(settings.LibraryIds))
        {
            var result = await store.SummarizeAsync(item, cancellationToken).ConfigureAwait(false);
            var decision = queue.Decide(item, rules);
            titles.Add(new TitleOverview(
                item.Id,
                libraryManager.Describe(item),
                result is null ? TitleState.Waiting : result.Preview ? TitleState.Preview : TitleState.Analysed,
                result is null or { Preview: true } && File.Exists(store.ProgressPath(item)),
                result?.GeneratedAt.UtcDateTime,
                await store.IsAwayFromMediaAsync(item, cancellationToken).ConfigureAwait(false),
                decision.Mode,
                decision.Rule,
                result?.NamedPeople(settings.MinConfidence),
                result?.Voices is { } heard ? new TitleVoices(heard.People.Count, heard.Speech, heard.NamedSpeech) : null));
        }

        return titles;
    }
}
