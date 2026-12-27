using Xunit;

namespace XRay.Core.Tests;

public sealed class WatchingThrottleTests
{
    private readonly List<TimeSpan> _waits = [];
    private readonly List<bool> _reports = [];

    private WatchingThrottle Throttle(Func<bool> watching, Func<WatchingMode> mode)
        => new(watching, mode, _reports.Add, (time, _) =>
        {
            _waits.Add(time);
            return Task.CompletedTask;
        });

    [Fact]
    public async Task NobodyWatching_GoesOn()
    {
        await Throttle(() => false, () => WatchingMode.Pause).PauseAsync(TimeSpan.FromMilliseconds(100), CancellationToken.None);

        Assert.Empty(_waits);
        Assert.Empty(_reports);
    }

    [Fact]
    public async Task SlowDown_RestsThreeTimesTheWork()
    {
        await Throttle(() => true, () => WatchingMode.SlowDown).PauseAsync(TimeSpan.FromMilliseconds(100), CancellationToken.None);

        Assert.Equal([TimeSpan.FromMilliseconds(300)], _waits);
        Assert.Empty(_reports);
    }

    [Fact]
    public async Task Pause_WaitsUntilPlaybackStops_AndSaysSo()
    {
        var checks = 0;

        // Watching for the first three checks.
        await Throttle(() => ++checks <= 3, () => WatchingMode.Pause).PauseAsync(TimeSpan.FromMilliseconds(100), CancellationToken.None);

        Assert.Equal([WatchingThrottle.CheckEvery, WatchingThrottle.CheckEvery], _waits);
        Assert.Equal([true, false], _reports);
    }

    [Fact]
    public async Task Pause_EndsWhenTheAdminSwitchesToSlowDown()
    {
        var mode = WatchingMode.Pause;
        var throttle = new WatchingThrottle(() => true, () => mode, _reports.Add, (time, _) =>
        {
            _waits.Add(time);
            mode = WatchingMode.SlowDown;
            return Task.CompletedTask;
        });

        await throttle.PauseAsync(TimeSpan.FromMilliseconds(100), CancellationToken.None);

        Assert.Single(_waits);
        Assert.Equal([true, false], _reports);
    }

    [Fact]
    public async Task Pause_StopsWhenCancelled_AndClearsTheReport()
    {
        using var stop = new CancellationTokenSource();
        var throttle = new WatchingThrottle(() => true, () => WatchingMode.Pause, _reports.Add, (_, token) =>
        {
            stop.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => throttle.PauseAsync(TimeSpan.Zero, stop.Token));

        Assert.Equal([true, false], _reports);
    }
}
