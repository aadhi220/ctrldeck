using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using CtrlDeck.Protocol;

namespace CtrlDeck.Hub;

/// <summary>
/// The hub's brain: connections, config, state, view, key handling. Every mutation happens
/// under one lock; sends are queued per peer, so nothing blocks while holding it.
/// </summary>
public sealed class HubCore : IDisposable
{
    public const string PcOffline = "PC offline";
    public const string NoResponse = "No response";

    public static readonly string Version =
        typeof(HubCore).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    private readonly object _gate = new();
    private readonly HubSettings _settings;
    private readonly HubOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<HubCore> _log;
    private readonly ConfigStore _store;
    private readonly long _started;
    private readonly List<Peer> _uis = [];
    private readonly Dictionary<string, PendingInvocation> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ControlThrottle> _throttles = new(StringComparer.Ordinal);
    private Peer? _agent;
    private DeckConfig? _config;
    private DeckState _state;
    private View _view;
    private long _nextId;

    public HubCore(HubSettings settings, HubOptions options, ILogger<HubCore> log)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);
        _settings = settings;
        _options = options;
        _time = options.Time;
        _log = log;
        _started = _time.GetTimestamp();
        _store = new ConfigStore(settings.DataDir, log);
        _config = _store.Load();
        _view = Navigator.Initial(_config);
        _state = new DeckState { Hub = new HubState(Version, 0) };
    }

    private sealed record PendingInvocation(string KeyId, string? ToggleKeyId, bool ToggleNewValue, ITimer Timer);

    // ---- inspection (tests, logs) ---------------------------------------------------------

    public DeckConfig? Config { get { lock (_gate) return _config; } }

    public DeckState State { get { lock (_gate) return CurrentState(); } }

    public View View { get { lock (_gate) return _view; } }

    public bool AgentOnline { get { lock (_gate) return _agent is not null; } }

    public int UiCount { get { lock (_gate) return _uis.Count; } }

    // ---- connection lifecycle -------------------------------------------------------------

    public async Task HandleAsync(WebSocket ws, ClientRole expected, CancellationToken aborted)
    {
        ArgumentNullException.ThrowIfNull(ws);
        var peer = new Peer(ws, expected == ClientRole.Agent ? "agent" : "ui", _time);

        string? first;
        using (var hs = CancellationTokenSource.CreateLinkedTokenSource(aborted))
        {
            hs.CancelAfter(_options.IdleTimeout);
            first = await peer.ReceiveAsync(hs.Token).ConfigureAwait(false);
        }

        var error = CheckHello(first, expected, out var hello);
        if (error is not null)
        {
            _log.Rejected(expected, error.Code, error.Message);
            peer.Send(Envelope.Serialize(MessageTypes.Error, error));
            peer.RequestClose(WebSocketCloseStatus.PolicyViolation, error.Code);
            await WaitQuietly(peer.SendLoop).ConfigureAwait(false);
            return;
        }

        peer.Send(Envelope.Serialize(MessageTypes.Welcome, new WelcomePayload(Version, Envelope.CurrentVersion)));
        lock (_gate)
        {
            if (expected == ClientRole.Agent) RegisterAgent(peer, hello!);
            else RegisterUi(peer, hello!);
        }

        using var live = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        var liveness = RunLivenessAsync(peer, live.Token);
        try
        {
            while (await peer.ReceiveAsync(aborted).ConfigureAwait(false) is { } msg)
            {
                lock (_gate)
                {
                    try
                    {
                        if (expected == ClientRole.Agent) OnAgentMessage(peer, msg);
                        else OnUiMessage(peer, msg);
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        _log.HandlerError(e, peer.Name);
                    }
                }
            }
        }
        finally
        {
            await live.CancelAsync().ConfigureAwait(false);
            lock (_gate)
            {
                if (expected == ClientRole.Agent) UnregisterAgent(peer);
                else UnregisterUi(peer);
            }

            peer.RequestClose(WebSocketCloseStatus.NormalClosure, "bye");
            await WaitQuietly(peer.SendLoop).ConfigureAwait(false);
            await WaitQuietly(liveness).ConfigureAwait(false);
        }
    }

    private static async Task WaitQuietly(Task t)
    {
        try
        {
            await t.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            // best effort; the socket is torn down by the server afterwards
        }
    }

    private ErrorPayload? CheckHello(string? json, ClientRole expected, out HelloPayload? hello)
    {
        hello = null;
        var env = json is null ? null : Envelope.Parse(json);
        if (env is null || env.Type != MessageTypes.Hello)
            return new ErrorPayload(ErrorCodes.BadHello, "first message must be hello");
        if (env.V != Envelope.CurrentVersion)
            return new ErrorPayload(ErrorCodes.UnsupportedVersion, $"hub speaks protocol {Envelope.CurrentVersion}, got {env.V}");
        hello = env.PayloadAs<HelloPayload>();
        if (hello is null) return new ErrorPayload(ErrorCodes.BadHello, "hello payload is invalid");
        if (hello.Role != expected)
            return new ErrorPayload(ErrorCodes.BadHello, $"this endpoint is for role '{(expected == ClientRole.Agent ? "agent" : "ui")}'");
        if (expected != ClientRole.Agent) return null;

        if (string.IsNullOrWhiteSpace(_settings.Token))
            return new ErrorPayload(ErrorCodes.BadToken, "hub has no token configured (hub.json missing?)");
        var a = Encoding.UTF8.GetBytes(_settings.Token.Trim());
        var b = Encoding.UTF8.GetBytes(hello.Token?.Trim() ?? "");
        return CryptographicOperations.FixedTimeEquals(a, b) ? null : new ErrorPayload(ErrorCodes.BadToken, "bad token");
    }

    private async Task RunLivenessAsync(Peer peer, CancellationToken ct)
    {
        var tick = TimeSpan.FromMilliseconds(Math.Clamp(Math.Min(_options.PingInterval.TotalMilliseconds, _options.IdleTimeout.TotalMilliseconds) / 4, 10, 1000));
        var lastPing = _time.GetTimestamp();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(tick, _time, ct).ConfigureAwait(false);
                if (peer.SinceLastReceived >= _options.IdleTimeout)
                {
                    _log.PeerSilent(peer.Name, peer.SinceLastReceived.TotalSeconds);
                    peer.Abort();
                    return;
                }

                if (_time.GetElapsedTime(lastPing) >= _options.PingInterval)
                {
                    lastPing = _time.GetTimestamp();
                    peer.Send(Envelope.Serialize(MessageTypes.Ping, new { }, NewId("p")));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // connection ended
        }
    }

    private void RegisterAgent(Peer peer, HelloPayload hello)
    {
        if (_agent is { } old)
        {
            _log.AgentReplaced();
            old.RequestClose(WebSocketCloseStatus.NormalClosure, "replaced by a new agent connection");
        }

        _agent = peer;
        peer.Name = $"agent '{hello.Machine ?? "?"}'";
        _log.AgentConnected(hello.Machine, hello.AgentVersion, hello.Capabilities);
        PatchHubDomain(new StatePatch { Agent = new AgentState(true, hello.Machine, hello.AgentVersion, NowMs()) });
    }

    private void UnregisterAgent(Peer peer)
    {
        if (!ReferenceEquals(_agent, peer)) return;   // already replaced by a newer connection
        _agent = null;
        _log.AgentDisconnected();
        var a = _state.Agent;
        PatchHubDomain(new StatePatch { Agent = a with { Online = false, LastSeen = NowMs() } });

        foreach (var (id, p) in _pending.ToList())
        {
            p.Timer.Dispose();
            _pending.Remove(id);
            Feedback(p.KeyId, false, PcOffline);
        }

        DisposeThrottles();
    }

    private void RegisterUi(Peer peer, HelloPayload hello)
    {
        _uis.Add(peer);
        peer.Name = $"ui#{_uis.Count}";
        _log.UiConnected(hello.ClientVersion, hello.Screen?.Width, hello.Screen?.Height, _uis.Count);
        peer.Send(SnapshotJson());
    }

    private void UnregisterUi(Peer peer)
    {
        if (_uis.Remove(peer)) _log.UiDisconnected(_uis.Count);
    }

    // ---- agent messages -------------------------------------------------------------------

    private void OnAgentMessage(Peer peer, string json)
    {
        if (!ReferenceEquals(_agent, peer)) return;   // a replaced connection draining
        var env = Envelope.Parse(json);
        if (env is null) return;
        switch (env.Type)
        {
            case MessageTypes.Ping:
                peer.Send(Envelope.Serialize(MessageTypes.Pong, new { }, env.Id));
                break;
            case MessageTypes.ConfigPush:
                OnConfigPush(peer, env);
                break;
            case MessageTypes.StatePatch:
                if (env.PayloadAs<StatePatchPayload>()?.Patch is { } patch) OnAgentStatePatch(patch);
                break;
            case MessageTypes.ActionResult:
                if (env.PayloadAs<ActionResultPayload>() is { } r) OnActionResult(r);
                break;
        }
    }

    private void OnConfigPush(Peer peer, Envelope env)
    {
        var push = env.PayloadAs<ConfigPushPayload>();
        if (push?.Config is null)
        {
            _log.ConfigUnparseable();
            peer.Send(Envelope.Serialize(MessageTypes.Error, new ErrorPayload(ErrorCodes.InvalidConfig, "config could not be parsed"), env.Id));
            return;
        }

        var errors = ConfigValidator.Validate(push.Config);
        if (errors.Count > 0)
        {
            var message = string.Join("; ", errors);
            _log.ConfigRejected(push.Source, errors);
            peer.Send(Envelope.Serialize(MessageTypes.Error, new ErrorPayload(ErrorCodes.InvalidConfig, message), env.Id));
            return;
        }

        var hash = ConfigStore.Hash(push.Config);
        var changed = _config is null || ConfigStore.Hash(_config) != hash;
        _config = push.Config;
        if (changed)
        {
            _store.Save(push.Config);
            DisposeThrottles();
            _log.ConfigAccepted(push.Source, push.Config.Pages.Count, hash);
        }

        peer.Send(Envelope.Serialize(MessageTypes.ConfigAccepted, new ConfigAcceptedPayload(hash), env.Id));
        _view = Navigator.Reconcile(_config, _view);
        Broadcast(SnapshotJson());
    }

    private void OnAgentStatePatch(StatePatch patch)
    {
        // hub-owned domains are not the agent's to set
        var p = patch with { Hub = null, Agent = null, Toggles = null };
        if (p is { Mic: null, Media: null, Volume: null, AudioDevices: null, Foreground: null, Stats: null }) return;

        p = p with { Media = KeepArt(_state.Media, p.Media) };

        var oldProcess = _state.Foreground.Process;
        _state = _state.Apply(p);
        Broadcast(Envelope.Serialize(MessageTypes.StatePatch, new StatePatchPayload(p)));

        if (p.Foreground is { } fg && _config is { } cfg && Navigator.OnForegroundChanged(cfg, _view, oldProcess, fg.Process) is { } next)
        {
            _log.ForegroundView(fg.Process, next.PageId, next.Reason);
            SetView(next);
        }
    }

    /// <summary>
    /// The agent only sends artDataUrl when the track changes, but a media patch replaces the whole
    /// domain: carry the current art over while (app, title, artist) stay the same.
    /// </summary>
    internal static MediaState? KeepArt(MediaState current, MediaState? incoming) =>
        incoming is { ArtDataUrl: null } m && current.ArtDataUrl is { } art
            && m.App == current.App && m.Title == current.Title && m.Artist == current.Artist
            ? m with { ArtDataUrl = art }
            : incoming;

    private void OnActionResult(ActionResultPayload r)
    {
        if (!_pending.Remove(r.InvocationId, out var p)) return;   // late, timed out, or a slider update
        p.Timer.Dispose();
        if (r.Ok && p.ToggleKeyId is { } tk) SetToggle(tk, p.ToggleNewValue);
        if (!r.Ok) _log.KeyFailed(p.KeyId, r.Message);
        Feedback(p.KeyId, r.Ok, r.Message);
    }

    // ---- UI messages ----------------------------------------------------------------------

    private void OnUiMessage(Peer peer, string json)
    {
        var env = Envelope.Parse(json);
        if (env is null) return;
        switch (env.Type)
        {
            case MessageTypes.Ping:
                peer.Send(Envelope.Serialize(MessageTypes.Pong, new { }, env.Id));
                break;
            case MessageTypes.KeyTrigger:
                if (env.PayloadAs<KeyTriggerPayload>() is { } kt) OnKeyTrigger(kt);
                break;
            case MessageTypes.ControlSet:
                if (env.PayloadAs<ControlSetPayload>() is { } cs) OnControlSet(cs);
                break;
            case MessageTypes.PageSelect:
                if (env.PayloadAs<PageSelectPayload>() is { } ps && _config is { } cfg)
                {
                    if (Navigator.Select(cfg, _view, ps.PageId) is { } next) SetView(next);
                    else _log.UnknownPage(ps.PageId);
                }

                break;
        }
    }

    private void OnKeyTrigger(KeyTriggerPayload t)
    {
        if (_config is null)
        {
            Feedback(t.KeyId, false, "No config");
            return;
        }

        var key = Navigator.Find(_config, t.PageId)?.Keys.FirstOrDefault(k => k.Id == t.KeyId);
        if (key is null)
        {
            Feedback(t.KeyId, false, "Unknown key");
            return;
        }

        DeckAction? action;
        string? toggleKey = null;
        var toggleNew = false;
        switch (t.Trigger)
        {
            case KeyTriggerKind.Tap when key.Toggle is { } tg:
                var on = tg.State is { } path ? StatePath.ReadBool(_state, path) : _state.Toggles.GetValueOrDefault(key.Id);
                action = on ? tg.Off : tg.On;
                if (tg.State is null)
                {
                    toggleKey = key.Id;
                    toggleNew = !on;
                }

                break;
            case KeyTriggerKind.Tap:
                action = key.Action;
                break;
            case KeyTriggerKind.Hold:
                action = key.Hold;
                break;
            case KeyTriggerKind.DoubleTap:
                action = key.DoubleTap;
                break;
            default:
                action = null;
                break;
        }

        if (action is null)
        {
            Feedback(key.Id, false, "No action");
            return;
        }

        if (action.IsHubLocal)
        {
            var next = action switch
            {
                PageAction pa => Navigator.Select(_config, _view, pa.Page),
                BackAction => Navigator.Back(_config, _view),
                _ => null,
            };
            if (next is null)
            {
                Feedback(key.Id, false, "Unknown page");
                return;
            }

            if (toggleKey is not null) SetToggle(toggleKey, toggleNew);
            SetView(next);
            return;
        }

        if (_agent is null)
        {
            Feedback(key.Id, false, PcOffline);
            return;
        }

        var id = NewId("inv");
        var timer = _time.CreateTimer(OnInvocationTimeout, id, _options.ActionTimeout, Timeout.InfiniteTimeSpan);
        _pending[id] = new PendingInvocation(key.Id, toggleKey, toggleNew, timer);
        _agent.Send(Envelope.Serialize(MessageTypes.ActionInvoke, new ActionInvokePayload(id, key.Id, t.Trigger, action)));
    }

    private void OnInvocationTimeout(object? state)
    {
        lock (_gate)
        {
            if (state is not string id || !_pending.Remove(id, out var p)) return;
            p.Timer.Dispose();
            _log.KeyTimeout(p.KeyId, _options.ActionTimeout.TotalSeconds);
            Feedback(p.KeyId, false, NoResponse);
        }
    }

    private void OnControlSet(ControlSetPayload c)
    {
        if (_config is null || _agent is null || double.IsNaN(c.Value)) return;
        var page = Navigator.Find(_config, c.PageId);
        if (page?.Strip?.OfType<SliderControl>().FirstOrDefault(s => s.Id == c.ControlId) is not { } slider) return;

        var throttleKey = page.Id + "/" + slider.Id;
        if (!_throttles.TryGetValue(throttleKey, out var throttle))
        {
            throttle = new ControlThrottle(_options.ControlInterval, _time, _gate, (v, _) => InvokeSlider(slider, v));
            _throttles[throttleKey] = throttle;
        }

        throttle.Submit(Math.Clamp(c.Value, 0, 1), c.Final);
    }

    private void InvokeSlider(SliderControl slider, double value)
    {
        // slider invokes are fire-and-forget: the agent's volume state patch is the feedback
        _agent?.Send(Envelope.Serialize(MessageTypes.ActionInvoke,
            new ActionInvokePayload(NewId("vol"), slider.Id, KeyTriggerKind.Tap, new VolumeAction(slider.Target, VolumeCommand.Set, value))));
    }

    // ---- helpers --------------------------------------------------------------------------

    private void SetView(View next)
    {
        if (Navigator.SameView(next, _view)) return;
        _view = next;
        Broadcast(Envelope.Serialize(MessageTypes.View, next));
    }

    private void SetToggle(string keyId, bool value)
    {
        var toggles = new Dictionary<string, bool>(_state.Toggles, StringComparer.Ordinal) { [keyId] = value };
        PatchHubDomain(new StatePatch { Toggles = toggles });
    }

    private void PatchHubDomain(StatePatch patch)
    {
        _state = _state.Apply(patch);
        Broadcast(Envelope.Serialize(MessageTypes.StatePatch, new StatePatchPayload(patch)));
    }

    private void Feedback(string keyId, bool ok, string? message) =>
        Broadcast(Envelope.Serialize(MessageTypes.KeyFeedback, new KeyFeedbackPayload(keyId, ok, message)));

    private void Broadcast(string json)
    {
        foreach (var ui in _uis.ToList()) ui.Send(json);
    }

    private DeckState CurrentState() =>
        _state with { Hub = new HubState(Version, (long)_time.GetElapsedTime(_started).TotalSeconds) };

    private string SnapshotJson() =>
        Envelope.Serialize(MessageTypes.Snapshot, new SnapshotPayload(_config, CurrentState(), _view));

    // unique across hub restarts too, so a late result from before a restart never matches
    private readonly string _runId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3));

    private string NewId(string prefix) => $"{prefix}-{_runId}-{Interlocked.Increment(ref _nextId)}";

    private long NowMs() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    private void DisposeThrottles()
    {
        foreach (var t in _throttles.Values) t.Dispose();
        _throttles.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var p in _pending.Values) p.Timer.Dispose();
            _pending.Clear();
            DisposeThrottles();
        }
    }
}
