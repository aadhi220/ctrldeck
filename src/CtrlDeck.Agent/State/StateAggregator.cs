using System.Text.Json;
using CtrlDeck.Protocol;

namespace CtrlDeck.Agent.State;

/// <summary>
/// Collects the agent-owned state domains from the providers. Each update replaces whole domains;
/// unchanged domains are dropped; changes are coalesced for 50 ms (the first change starts the
/// window, so a continuous stream still goes out every 50 ms) and sent as one state.patch.
/// <c>media.artDataUrl</c> is only sent when the track or the art changes (PROTOCOL.md §5);
/// a full sync always includes it.
/// </summary>
internal sealed class StateAggregator : IDisposable
{
    public static readonly TimeSpan Window = TimeSpan.FromMilliseconds(50);

    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _lastJson = new(StringComparer.Ordinal);
    private Action<StatePatch>? _sink;
    private StatePatch _current = new();
    private StatePatch _pending = new();
    private bool _hasPending;
    private ITimer? _timer;
    private string? _sentTrackKey;
    private string? _sentArt;

    public StateAggregator(TimeProvider time) => _time = time;

    /// <summary>Everything known right now (media includes art).</summary>
    public StatePatch Current
    {
        get { lock (_gate) return _current; }
    }

    /// <summary>
    /// Sends the full current state through <paramref name="send"/> and from then on delivers
    /// coalesced patches to it, both under one lock so nothing is lost or reordered around a (re)connect.
    /// </summary>
    public void BeginSync(Action<StatePatch> send)
    {
        ArgumentNullException.ThrowIfNull(send);
        lock (_gate)
        {
            _hasPending = false;
            _pending = new StatePatch();
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (_current.Media is { } m)
            {
                _sentTrackKey = TrackKey(m);
                _sentArt = m.ArtDataUrl;
            }
            send(_current);
            _sink = send;
        }
    }

    /// <summary>Stops delivering patches (socket gone); state keeps being tracked.</summary>
    public void EndSync()
    {
        lock (_gate) _sink = null;
    }

    public void Update(StatePatch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        lock (_gate)
        {
            var changed = false;
            if (Changed("mic", patch.Mic)) { _current = _current with { Mic = patch.Mic }; _pending = _pending with { Mic = patch.Mic }; changed = true; }
            if (Changed("media", patch.Media)) { _current = _current with { Media = patch.Media }; _pending = _pending with { Media = patch.Media }; changed = true; }
            if (Changed("volume", patch.Volume)) { _current = _current with { Volume = patch.Volume }; _pending = _pending with { Volume = patch.Volume }; changed = true; }
            if (Changed("audioDevices", patch.AudioDevices)) { _current = _current with { AudioDevices = patch.AudioDevices }; _pending = _pending with { AudioDevices = patch.AudioDevices }; changed = true; }
            if (Changed("foreground", patch.Foreground)) { _current = _current with { Foreground = patch.Foreground }; _pending = _pending with { Foreground = patch.Foreground }; changed = true; }
            if (Changed("stats", patch.Stats)) { _current = _current with { Stats = patch.Stats }; _pending = _pending with { Stats = patch.Stats }; changed = true; }
            if (!changed || _hasPending) return;
            _hasPending = true;
            _timer ??= _time.CreateTimer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _timer.Change(Window, Timeout.InfiniteTimeSpan);
        }
    }

    private bool Changed<T>(string domain, T? value) where T : class
    {
        if (value is null) return false;
        var json = JsonSerializer.Serialize(value, DeckJson.Options);
        if (_lastJson.TryGetValue(domain, out var last) && last == json) return false;
        _lastJson[domain] = json;
        return true;
    }

    /// <summary>Sends what is pending now (the timer calls this; tests may too).</summary>
    public void Flush()
    {
        lock (_gate)
        {
            if (!_hasPending) return;
            var patch = _pending;
            _pending = new StatePatch();
            _hasPending = false;
            if (_sink is null) return;
            if (patch.Media is { } m)
            {
                var key = TrackKey(m);
                if (key == _sentTrackKey && m.ArtDataUrl == _sentArt)
                {
                    patch = patch with { Media = m with { ArtDataUrl = null } };
                }
                else
                {
                    _sentTrackKey = key;
                    _sentArt = m.ArtDataUrl;
                }
            }
            _sink(patch);
        }
    }

    internal static string TrackKey(MediaState m) => string.Join('\u001f', m.App, m.Title, m.Artist, m.Album);

    public void Dispose()
    {
        lock (_gate) _timer?.Dispose();
    }
}
