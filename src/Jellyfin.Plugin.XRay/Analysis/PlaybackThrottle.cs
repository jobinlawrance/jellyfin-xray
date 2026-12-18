using MediaBrowser.Controller.Session;
using XRay.Core;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>Slows analysis to about a quarter of full speed while anyone is watching something.</summary>
public class PlaybackThrottle(ISessionManager sessions) : IWorkThrottle
{
    private const int RestPerWork = 3;

    public Task PauseAsync(TimeSpan lastWork, CancellationToken cancellationToken)
        => sessions.Sessions.Any(s => s.NowPlayingItem is not null && s.PlayState?.IsPaused != true)
            ? Task.Delay(lastWork * RestPerWork, cancellationToken)
            : Task.CompletedTask;
}
