namespace CtrlDeck.Agent.Connection;

/// <summary>Reconnect delays: 1 s, 2 s, 4 s, 8 s, then 15 s forever; <see cref="Reset"/> after a welcome.</summary>
internal sealed class Backoff
{
    public static readonly TimeSpan Initial = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan Cap = TimeSpan.FromSeconds(15);

    private TimeSpan _next = Initial;

    public TimeSpan Next()
    {
        var current = _next;
        var doubled = _next * 2;
        _next = doubled > Cap ? Cap : doubled;
        return current;
    }

    public void Reset() => _next = Initial;
}
