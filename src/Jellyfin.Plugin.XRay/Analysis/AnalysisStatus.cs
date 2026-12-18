namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>What the analysis is doing, for the settings page. Also keeps the outcome of the last run.</summary>
public class AnalysisStatus
{
    private readonly Lock _lock = new();
    private string _stage = string.Empty;
    private string? _title;
    private bool _usesGpu;
    private int _total;
    private int _finished;
    private int _skipped;
    private int _failed;
    private double _titleProgress;

    public AnalysisSnapshot Current
    {
        get
        {
            lock (_lock)
            {
                return new AnalysisSnapshot(_stage, _title, _titleProgress, _total, _finished, _skipped, _failed, _usesGpu);
            }
        }
    }

    /// <summary>Begins a new run, or the next step of getting one ready.</summary>
    public void Prepare(string stage, int total = 0)
    {
        lock (_lock)
        {
            (_stage, _title, _total, _finished, _skipped, _failed, _titleProgress) = (stage, null, total, 0, 0, 0, 0);
        }
    }

    public void StartTitle(string title, bool usesGpu)
    {
        lock (_lock)
        {
            (_stage, _title, _usesGpu, _titleProgress) = (string.Empty, title, usesGpu, 0);
        }
    }

    public void Report(double titleProgress)
    {
        lock (_lock)
        {
            _titleProgress = titleProgress;
        }
    }

    public void EndTitle(TitleOutcome outcome)
    {
        lock (_lock)
        {
            _ = outcome switch
            {
                TitleOutcome.Finished => _finished++,
                TitleOutcome.Skipped => _skipped++,
                _ => _failed++
            };
            (_title, _titleProgress) = (null, 0);
        }
    }
}

public enum TitleOutcome
{
    Finished,

    /// <summary>The cast has no portraits to compare with.</summary>
    Skipped,
    Failed
}

/// <param name="Stage">What is happening before the first title; empty afterwards.</param>
/// <param name="Title">The title being analysed, if any.</param>
/// <param name="TitleProgress">How far through that title, from 0 to 1.</param>
/// <param name="Total">Titles in this run.</param>
public sealed record AnalysisSnapshot(
    string Stage,
    string? Title,
    double TitleProgress,
    int Total,
    int Finished,
    int Skipped,
    int Failed,
    bool UsesGpu);
