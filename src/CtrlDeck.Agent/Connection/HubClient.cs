using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using CtrlDeck.Agent.Actions;
using CtrlDeck.Agent.Config;
using CtrlDeck.Agent.State;
using CtrlDeck.Agent.Util;
using CtrlDeck.Protocol;

namespace CtrlDeck.Agent.Connection;

internal enum HubStatus { NotConfigured, Connecting, Connected, Disconnected }

internal sealed record EmptyPayload;

/// <summary>
/// The outbound WebSocket to the hub (PROTOCOL.md §2–4): hello → welcome, then config.push and a
/// full state.patch; ping every 10 s, a silent hub for 30 s is dropped; reconnects forever with
/// <see cref="Backoff"/>, immediately when woken (resume from sleep, network change while down).
/// </summary>
internal sealed class HubClient : IDisposable
{
    public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);
    private const int MaxMessageBytes = 8 * 1024 * 1024;

    private readonly Func<AgentSettings> _settings;
    private readonly StateAggregator _state;
    private readonly ConfigWatcher _config;
    private readonly ActionRunner _runner;
    private readonly string _version;
    private readonly Backoff _backoff = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private CancellationTokenSource _wake = new();
    private CancellationTokenSource? _connection;
    private Channel<string>? _out;
    private long _lastReceivedTicks;
    private long _probeDeadlineTicks;
    private int _pingCounter;
    private Task? _loop;

    public HubClient(Func<AgentSettings> settings, StateAggregator state, ConfigWatcher config, ActionRunner runner, string version)
    {
        _settings = settings;
        _state = state;
        _config = config;
        _runner = runner;
        _version = version;
    }

    public static readonly IReadOnlyList<string> Capabilities = ["audio", "media", "input", "foreground", "stats"];

    public HubStatus Status { get; private set; } = HubStatus.Disconnected;
    public string? StatusDetail { get; private set; }

    /// <summary>Raised on a pool thread.</summary>
    public event Action<HubStatus, string?>? StatusChanged;
    public event Action<string>? ConfigRejected;
    public event Action<string>? ConfigAccepted;

    public void Start() => _loop = Task.Run(RunAsync);

    /// <summary>Drop the current socket (if any) and connect again right away.</summary>
    public void ReconnectNow(string reason)
    {
        Log.Info($"reconnect now: {reason}");
        lock (_gate)
        {
            _connection?.Cancel();
            _wake.Cancel();
        }
    }

    /// <summary>Network changed: probe a live connection with a ping, or skip the backoff wait when down.</summary>
    public void NetworkChanged()
    {
        if (Status == HubStatus.Connected)
        {
            Interlocked.Exchange(ref _probeDeadlineTicks, DateTime.UtcNow.Add(ProbeTimeout).Ticks);
            SendPing();
        }
        else
        {
            lock (_gate) _wake.Cancel();
        }
    }

    public void PushConfig(DeckConfig config) =>
        Enqueue(Envelope.Serialize(MessageTypes.ConfigPush, new ConfigPushPayload(config, _config.SourceName)));

    private void SetStatus(HubStatus status, string? detail = null)
    {
        if (Status == status && StatusDetail == detail) return;
        Status = status;
        StatusDetail = detail;
        StatusChanged?.Invoke(status, detail);
    }

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            AgentSettings settings;
            try
            {
                settings = _settings();
            }
            catch (Exception ex)
            {
                Log.Error("cannot read agent.json", ex);
                settings = new AgentSettings();
            }

            TimeSpan delay;
            if (!settings.IsConfigured)
            {
                SetStatus(HubStatus.NotConfigured, "set hubUrl and token in agent.json");
                delay = Backoff.Cap; // re-read agent.json now and then
            }
            else
            {
                SetStatus(HubStatus.Connecting);
                string? why;
                try
                {
                    why = await ConnectOnceAsync(settings, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    why = Describe(ex);
                }
                if (ct.IsCancellationRequested) break;
                SetStatus(HubStatus.Disconnected, why);
                delay = _backoff.Next();
                Log.Info($"disconnected ({why}); retry in {delay.TotalSeconds:0} s");
            }

            CancellationToken wake;
            lock (_gate)
            {
                if (_wake.IsCancellationRequested)
                {
                    _wake.Dispose();
                    _wake = new CancellationTokenSource();
                    continue; // woken while connecting: retry immediately
                }
                wake = _wake.Token;
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, wake);
            try
            {
                await Task.Delay(delay, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            lock (_gate)
            {
                if (_wake.IsCancellationRequested)
                {
                    _wake.Dispose();
                    _wake = new CancellationTokenSource();
                }
            }
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        WebSocketException w when w.InnerException is { } inner => ActionDispatcher.Short(inner.Message),
        _ => ActionDispatcher.Short(ex.Message),
    };

    /// <summary>One connection from connect to close; returns why it ended.</summary>
    private async Task<string> ConnectOnceAsync(AgentSettings settings, CancellationToken stop)
    {
        if (!Uri.TryCreate(settings.HubUrl, UriKind.Absolute, out var uri) || (uri.Scheme != "ws" && uri.Scheme != "wss"))
            return $"bad hubUrl '{settings.HubUrl}'";

        using var connection = CancellationTokenSource.CreateLinkedTokenSource(stop);
        lock (_gate) _connection = connection;
        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.Zero; // liveness is the protocol's ping/pong
        var ct = connection.Token;
        try
        {
            using (var hs = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                hs.CancelAfter(HandshakeTimeout);
                await ws.ConnectAsync(uri, hs.Token).ConfigureAwait(false);
                var hello = new HelloPayload(ClientRole.Agent, settings.Token, _version, Environment.MachineName, Capabilities);
                await SendRawAsync(ws, Envelope.Serialize(MessageTypes.Hello, hello), hs.Token).ConfigureAwait(false);
                var first = await ReceiveAsync(ws, hs.Token).ConfigureAwait(false);
                if (first is null) return "hub closed the connection during hello";
                var env = Envelope.Parse(first);
                if (env?.Type == MessageTypes.Error)
                {
                    var err = env.PayloadAs<ErrorPayload>();
                    Log.Warn($"hub refused hello: {err?.Code} {err?.Message}");
                    return err?.Code == ErrorCodes.BadToken ? "hub rejected the token" : $"hub error: {err?.Message ?? err?.Code}";
                }
                if (env?.Type != MessageTypes.Welcome) return $"expected welcome, got '{env?.Type ?? "garbage"}'";
                var welcome = env.PayloadAs<WelcomePayload>();
                Log.Info($"connected to hub {welcome?.HubVersion} at {uri}");
            }

            _backoff.Reset();
            Interlocked.Exchange(ref _lastReceivedTicks, DateTime.UtcNow.Ticks);
            Interlocked.Exchange(ref _probeDeadlineTicks, 0);
            var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
            var sender = SendLoopAsync(ws, channel.Reader, ct);

            // config first, then the full state; from then on patches flow through the aggregator
            lock (_gate) _out = channel;
            if (_config.Current is { } cfg) PushConfig(cfg);
            _state.BeginSync(patch => channel.Writer.TryWrite(Envelope.Serialize(MessageTypes.StatePatch, new StatePatchPayload(patch))));
            SetStatus(HubStatus.Connected);

            var receiver = ReceiveLoopAsync(ws, ct);
            var watchdog = WatchdogAsync(ct);
            var ended = await Task.WhenAny(receiver, watchdog, sender).ConfigureAwait(false);
            var reason = ended.IsCompletedSuccessfully && ended is Task<string> t ? t.Result
                : ended.Exception?.GetBaseException() is { } ex ? Describe(ex)
                : stop.IsCancellationRequested ? "stopping" : "reconnect requested";
            await connection.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(Ignore(receiver), Ignore(watchdog), Ignore(sender)).ConfigureAwait(false);
            return reason;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested && !connection.IsCancellationRequested)
        {
            return "hub did not answer";
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return "reconnect requested";
        }
        finally
        {
            _state.EndSync();
            lock (_gate)
            {
                _out?.Writer.TryComplete();
                _out = null;
                _connection = null;
            }
            if (ws.State == WebSocketState.Open)
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", closeCts.Token).ConfigureAwait(false); }
                catch (Exception) { }
            }
        }
    }

    private static async Task Ignore(Task t)
    {
        try { await t.ConfigureAwait(false); }
        catch (Exception) { }
    }

    private async Task<string> ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var text = await ReceiveAsync(ws, ct).ConfigureAwait(false);
            if (text is null) return "hub closed the connection";
            Interlocked.Exchange(ref _lastReceivedTicks, DateTime.UtcNow.Ticks);
            Interlocked.Exchange(ref _probeDeadlineTicks, 0);
            var env = Envelope.Parse(text);
            if (env is null)
            {
                Log.Warn("ignored unparsable message from hub");
                continue;
            }
            Handle(env);
        }
        return "stopping";
    }

    private void Handle(Envelope env)
    {
        switch (env.Type)
        {
            case MessageTypes.Ping:
                Enqueue(Envelope.Serialize(MessageTypes.Pong, new EmptyPayload(), env.Id));
                break;
            case MessageTypes.ActionInvoke:
                var invoke = env.PayloadAs<ActionInvokePayload>();
                if (invoke is null)
                {
                    Log.Warn("ignored action.invoke with a bad payload");
                    break;
                }
                Log.Info($"action {invoke.InvocationId} key '{invoke.KeyId}' ({invoke.Trigger}): {invoke.Action.GetType().Name.Replace("Action", "", StringComparison.Ordinal)}");
                _runner.Enqueue(invoke.Action, outcome =>
                {
                    if (!outcome.Ok) Log.Info($"action {invoke.InvocationId} failed: {outcome.Message}");
                    Enqueue(Envelope.Serialize(MessageTypes.ActionResult, new ActionResultPayload(invoke.InvocationId, outcome.Ok, outcome.Message)));
                });
                break;
            case MessageTypes.ConfigAccepted:
                var accepted = env.PayloadAs<ConfigAcceptedPayload>();
                Log.Info($"hub accepted config {accepted?.Hash}");
                ConfigAccepted?.Invoke(accepted?.Hash ?? "");
                break;
            case MessageTypes.Error:
                var error = env.PayloadAs<ErrorPayload>();
                Log.Warn($"hub error {error?.Code}: {error?.Message}");
                if (error?.Code == ErrorCodes.InvalidConfig) ConfigRejected?.Invoke(error.Message);
                break;
            default:
                break; // pong and unknown types: nothing to do (forward compatible)
        }
    }

    private async Task<string> WatchdogAsync(CancellationToken ct)
    {
        var nextPing = DateTime.UtcNow + PingInterval;
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            var now = DateTime.UtcNow;
            if (now - new DateTime(Interlocked.Read(ref _lastReceivedTicks), DateTimeKind.Utc) > SilenceTimeout) return "hub silent for 30 s";
            var probe = Interlocked.Read(ref _probeDeadlineTicks);
            if (probe != 0 && now.Ticks > probe) return "no answer after network change";
            if (now >= nextPing)
            {
                nextPing = now + PingInterval;
                SendPing();
            }
        }
    }

    private void SendPing() =>
        Enqueue(Envelope.Serialize(MessageTypes.Ping, new EmptyPayload(), $"a{Interlocked.Increment(ref _pingCounter)}"));

    private void Enqueue(string json)
    {
        lock (_gate) _out?.Writer.TryWrite(json);
    }

    private static async Task<string> SendLoopAsync(ClientWebSocket ws, ChannelReader<string> reader, CancellationToken ct)
    {
        await foreach (var json in reader.ReadAllAsync(ct).ConfigureAwait(false))
            await SendRawAsync(ws, json, ct).ConfigureAwait(false);
        return "send queue closed";
    }

    private static Task SendRawAsync(ClientWebSocket ws, string json, CancellationToken ct) =>
        ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)), WebSocketMessageType.Text, endOfMessage: true, ct);

    private static async Task<string?> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            message.Write(buffer, 0, result.Count);
            if (message.Length > MaxMessageBytes) throw new InvalidDataException("message from hub too large");
            if (result.EndOfMessage) break;
        }
        return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(3)); }
        catch (AggregateException) { }
        _stop.Dispose();
        lock (_gate) _wake.Dispose();
    }
}
