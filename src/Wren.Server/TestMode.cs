using System.Threading.Channels;

namespace Wren.Server;

/// <summary>Whether test mode is on, as the board stream's <c>mode</c> event carries it.</summary>
/// <param name="TestMode">True while Ops shows simulated data only.</param>
public sealed record ModeView(bool TestMode);

/// <summary>
/// Test mode (#34): Ops shows simulated data only, never mixed with real. The server holds two sets of state, the
/// real session board and polled sources and a simulated pair built from the same modules, and this says which one
/// pages are shown. The simulated board has no saved file; the <see cref="OpsSweeper"/> sweeps it on the real board's
/// interval, with the simulated process check's last report. Test mode is in memory only: off when Wren starts, never
/// saved. The real readers and the real board carry on while it is on.
/// </summary>
public sealed class TestMode(TimeProvider clock, OpsOptions options, SessionBoard board, OpsSources sources)
{
    private readonly Lock _lock = new();
    private readonly Lock _sweepLock = new();
    private readonly List<Channel<bool>> _subscribers = [];
    private bool _on;
    private LivenessReport _simulatedLiveness = LivenessReport.Off;

    /// <summary>The simulated session board: fed by the <see cref="Simulator"/>, never by the hook.</summary>
    public SessionBoard SimulatedBoard { get; } = SessionBoard.InMemory(clock);

    /// <summary>The simulated polled sources: the same slots and the same clock as the real ones.</summary>
    public OpsSources SimulatedSources { get; } = new(clock, options);

    /// <summary>True while pages are shown the simulated set.</summary>
    public bool On
    {
        get
        {
            lock (_lock)
                return _on;
        }
    }

    /// <summary>The board pages are shown now.</summary>
    public SessionBoard Board => BoardFor(On);

    /// <summary>The simulated board when <paramref name="testMode"/>, else the real one.</summary>
    public SessionBoard BoardFor(bool testMode) => testMode ? SimulatedBoard : board;

    /// <summary>The simulated sources when <paramref name="testMode"/>, else the real ones.</summary>
    public OpsSources SourcesFor(bool testMode) => testMode ? SimulatedSources : sources;

    /// <summary>
    /// Sweeps the simulated board as a simulated process check reporting <paramref name="report"/> would, and keeps
    /// that report for the timed sweeps after it, so a degraded Sessions stays degraded until the Test page recovers it.
    /// </summary>
    public void SweepSimulated(LivenessReport report)
    {
        lock (_sweepLock)
        {
            _simulatedLiveness = report;
            SimulatedBoard.Sweep(report);
        }
    }

    /// <summary>The timed sweep of the simulated board, with the simulated process check's last report.</summary>
    public void SweepSimulated()
    {
        // Under the lock, so a timed sweep can't apply an older report over one the Test page has just sent.
        lock (_sweepLock)
            SimulatedBoard.Sweep(_simulatedLiveness);
    }

    /// <summary>Turns test mode on or off, and tells every open page; each then gets the other set, whole.</summary>
    public void Set(bool on)
    {
        lock (_lock)
        {
            if (_on == on)
                return;
            _on = on;
            foreach (var subscriber in _subscribers)
                subscriber.Writer.TryWrite(on);
        }
    }

    /// <summary>
    /// Subscribes one page: the reader gets the mode at once, then again on each switch. Only the latest matters, so a
    /// slow reader skips ones it hasn't read yet.
    /// </summary>
    public Subscription Subscribe()
    {
        var channel = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (_lock)
        {
            channel.Writer.TryWrite(_on);
            _subscribers.Add(channel);
        }
        return new Subscription(channel.Reader, () =>
        {
            lock (_lock)
                _subscribers.Remove(channel);
            channel.Writer.TryComplete();
        });
    }

    /// <summary>One page's subscription to the mode; disposing it unsubscribes.</summary>
    /// <param name="modes">The mode now, then each switch.</param>
    /// <param name="unsubscribe">Removes the subscription.</param>
    public sealed class Subscription(ChannelReader<bool> modes, Action unsubscribe) : IDisposable
    {
        /// <summary>The mode now, then each switch: true for test mode.</summary>
        public ChannelReader<bool> Modes { get; } = modes;

        /// <inheritdoc />
        public void Dispose() => unsubscribe();
    }
}
