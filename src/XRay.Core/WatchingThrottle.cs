namespace XRay.Core;

/// <summary>What analysis does while someone is watching something on the server.</summary>
public enum WatchingMode
{
    /// <summary>Waits until nothing is playing, then carries on where it stopped.</summary>
    Pause,

    /// <summary>Carries on at about a quarter of full speed.</summary>
    SlowDown
}

/// <summary>Gives way to people watching, so playback and transcoding keep the machine's power.</summary>
/// <param name="anyoneWatching">Whether anything is playing now; paused playback doesn't count.</param>
/// <param name="mode">The admin's choice, read each time so a change applies at once.</param>
/// <param name="waiting">Told when a pause starts (true) and ends (false), to show why analysis has stopped.</param>
/// <param name="delay">Waits; replaced in tests.</param>
public sealed class WatchingThrottle(
    Func<bool> anyoneWatching,
    Func<WatchingMode> mode,
    Action<bool>? waiting = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : IWorkThrottle
{
    /// <summary>How often a pause checks whether playback has stopped.</summary>
    public static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);

    // Slowing down rests this many times as long as each frame took.
    private const int RestPerWork = 3;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task PauseAsync(TimeSpan lastWork, CancellationToken cancellationToken)
    {
        if (!anyoneWatching())
        {
            return;
        }

        if (mode() == WatchingMode.SlowDown)
        {
            await _delay(lastWork * RestPerWork, cancellationToken).ConfigureAwait(false);
            return;
        }

        // ffmpeg stops too once its output is full, so the whole analysis rests.
        waiting?.Invoke(true);
        try
        {
            while (anyoneWatching() && mode() == WatchingMode.Pause)
            {
                await _delay(CheckEvery, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            waiting?.Invoke(false);
        }
    }
}
