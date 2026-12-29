using XRay.Core;
using XRay.Core.Faces;

namespace Jellyfin.Plugin.XRay.Analysis;

public enum AnalysisStage
{
    Idle,
    FindingTitles,
    Downloading,
    LoadingModels,

    /// <summary>Naming faces found earlier again, in titles whose cast has grown.</summary>
    UpdatingNames,

    /// <summary>Bringing improvements in this version to titles analysed by earlier ones, without reading the video.</summary>
    Improving,

    /// <summary>Making rough results from trickplay images.</summary>
    Previewing,
    RecognisingFaces,

    /// <summary>Learning voices (beta) in titles whose faces are done.</summary>
    ListeningForVoices
}

public enum TitleOutcome
{
    Finished,

    /// <summary>The cast has no portraits to compare with.</summary>
    Skipped,
    Failed
}

/// <param name="Seconds">How long it took.</param>
public sealed record TitleResult(Guid Id, string Title, TitleOutcome Outcome, double Seconds, DateTime EndedUtc);

/// <summary>What the analysis is doing now, and what the current or last run has done.</summary>
public sealed record AnalysisSnapshot
{
    public AnalysisStage Stage { get; init; }

    public DownloadProgress? Download { get; init; }

    public bool UsesGpu { get; init; }

    public Guid TitleId { get; init; }

    public string? Title { get; init; }

    /// <summary>How far through the current title, from 0 to 1.</summary>
    public double TitleProgress { get; init; }

    public DateTime? TitleStartedUtc { get; init; }

    /// <summary>Paused until nobody is watching anything.</summary>
    public bool WaitingForPlayback { get; init; }

    /// <summary>Titles in this pass.</summary>
    public int Total { get; init; }

    public int Finished { get; init; }

    public int Skipped { get; init; }

    public int Failed { get; init; }

    /// <summary>The next few titles.</summary>
    public IReadOnlyList<string> Next { get; init; } = [];

    /// <summary>The latest results, newest first.</summary>
    public IReadOnlyList<TitleResult> Results { get; init; } = [];
}

/// <summary>Keeps the <see cref="AnalysisSnapshot"/> shown on the progress page. Forgotten when the server restarts.</summary>
public class AnalysisStatus
{
    private const int MaxNext = 5;
    private const int MaxResults = 50;
    private readonly Lock _lock = new();
    private IReadOnlyList<(Guid Id, string Name)> _titles = [];
    private AnalysisSnapshot _current = new();

    public AnalysisSnapshot Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    public void BeginRun() => Update(_ => new AnalysisSnapshot { Stage = AnalysisStage.FindingTitles });

    public void BeginLoading() => Update(s => s with { Stage = AnalysisStage.LoadingModels });

    /// <summary>Starts on a list of titles, of which some may already have had another kind of pass.</summary>
    public void BeginPass(AnalysisStage stage, IReadOnlyList<(Guid Id, string Name)> titles) => Update(_ =>
    {
        _titles = titles;
        return new AnalysisSnapshot { Stage = stage, Total = titles.Count, Next = titles.Take(MaxNext).Select(t => t.Name).ToList() };
    });

    public void ReportDownload(DownloadProgress download) => Update(s => s with
    {
        Download = download,

        // Checking and loading the models follows, and takes a few seconds.
        Stage = download.Received == download.Size ? AnalysisStage.LoadingModels : AnalysisStage.Downloading
    });

    public void BeginTitle(int index, bool usesGpu) => Update(s => s with
    {
        Download = null,
        UsesGpu = usesGpu,
        TitleId = _titles[index].Id,
        Title = _titles[index].Name,
        TitleProgress = 0,
        TitleStartedUtc = DateTime.UtcNow,
        Next = _titles.Skip(index + 1).Take(MaxNext).Select(t => t.Name).ToList()
    });

    public void ReportTitle(double progress) => Update(s => s.Title is null ? s : s with
    {
        TitleProgress = progress
    });

    public void EndTitle(TitleOutcome outcome) => Update(s =>
    {
        var now = DateTime.UtcNow;
        var result = new TitleResult(s.TitleId, s.Title!, outcome, (now - s.TitleStartedUtc!.Value).TotalSeconds, now);
        return s with
        {
            Title = null,
            Finished = s.Finished + (outcome == TitleOutcome.Finished ? 1 : 0),
            Skipped = s.Skipped + (outcome == TitleOutcome.Skipped ? 1 : 0),
            Failed = s.Failed + (outcome == TitleOutcome.Failed ? 1 : 0),
            Results = s.Results.Prepend(result).Take(MaxResults).ToList()
        };
    });

    public void ReportWaitingForPlayback(bool waiting) => Update(s => s with { WaitingForPlayback = waiting });

    /// <summary>Ends the run, whether it finished, failed or was stopped.</summary>
    public void EndRun() => Update(s => s with { Stage = AnalysisStage.Idle, Title = null, Download = null, Next = [], WaitingForPlayback = false });

    private void Update(Func<AnalysisSnapshot, AnalysisSnapshot> change)
    {
        lock (_lock)
        {
            _current = change(_current);
        }
    }
}
