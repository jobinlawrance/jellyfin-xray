using MediaBrowser.Controller.Session;
using XRay.Core;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>Pauses analysis, or slows it down, while anyone is watching something, as the admin chose.</summary>
public class PlaybackThrottle(ISessionManager sessions, AnalysisStatus status) : IWorkThrottle
{
    private readonly WatchingThrottle _throttle = new(
        () => sessions.Sessions.Any(s => s.NowPlayingItem is not null && s.PlayState?.IsPaused != true),
        () => Plugin.Settings.WhileWatching,
        status.ReportWaitingForPlayback);

    public Task PauseAsync(TimeSpan lastWork, CancellationToken cancellationToken) => _throttle.PauseAsync(lastWork, cancellationToken);
}
