namespace CtrlDeck.Hub;

/// <summary>
/// Limits slider updates for one control to one per <c>interval</c> (trailing edge: the newest
/// value wins). A <c>final</c> value is never dropped. All calls must hold <c>gate</c>; the timer
/// callback takes it itself, so the owner can share one lock for everything.
/// </summary>
public sealed class ControlThrottle(TimeSpan interval, TimeProvider time, object gate, Action<double, bool> send) : IDisposable
{
    private long _lastSent;
    private bool _sentAny;
    private double _pendingValue;
    private bool _pendingFinal;
    private bool _hasPending;
    private ITimer? _timer;

    public void Submit(double value, bool final)
    {
        // a new drag must not swallow a final value that is still waiting
        if (_hasPending && _pendingFinal && !final) Flush();

        if (_timer is null && (!_sentAny || time.GetElapsedTime(_lastSent) >= interval))
        {
            SendNow(value, final);
            return;
        }

        _pendingValue = value;
        _pendingFinal = final;
        _hasPending = true;
        if (_timer is null)
        {
            var due = interval - time.GetElapsedTime(_lastSent);
            if (due < TimeSpan.Zero) due = TimeSpan.Zero;
            _timer = time.CreateTimer(_ => { lock (gate) Flush(); }, null, due, Timeout.InfiniteTimeSpan);
        }
    }

    private void Flush()
    {
        _timer?.Dispose();
        _timer = null;
        if (!_hasPending) return;
        _hasPending = false;
        SendNow(_pendingValue, _pendingFinal);
    }

    private void SendNow(double value, bool final)
    {
        _lastSent = time.GetTimestamp();
        _sentAny = true;
        send(value, final);
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
