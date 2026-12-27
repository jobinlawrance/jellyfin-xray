using MediaBrowser.Controller.Library;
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

/// <summary>Says which titles in the chosen libraries have X-Ray data, going by what is saved.</summary>
public class LibraryOverview(AnalysisQueue queue, ResultStore store, ILibraryManager libraryManager)
{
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
