using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CtrlDeck.Agent.Actions;
using CtrlDeck.Agent.Config;
using CtrlDeck.Agent.Connection;
using CtrlDeck.Agent.State;
using CtrlDeck.Protocol;
using Xunit;

namespace CtrlDeck.Agent.Tests;

/// <summary>A bare WebSocket server on 127.0.0.1 standing in for the hub (no ASP.NET needed).</summary>
internal sealed class MiniHub : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public MiniHub() => _listener.Start();

    public string Url => $"ws://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/ws/agent";

    public async Task<Peer> AcceptAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var client = await _listener.AcceptTcpClientAsync(cts.Token);
        var stream = client.GetStream();
        var request = new StringBuilder();
        var buf = new byte[1];
        while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(buf, cts.Token) == 0) throw new IOException("closed during upgrade");
            request.Append((char)buf[0]);
        }
        var key = request.ToString().Split("\r\n").First(l => l.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))[18..].Trim();
#pragma warning disable CA5350 // SHA-1 is what RFC 6455 prescribes for Sec-WebSocket-Accept
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
#pragma warning restore CA5350
        var response = $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), cts.Token);
        return new Peer(client, WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero }));
    }

    public void Dispose() => _listener.Stop();

    internal sealed class Peer(TcpClient client, WebSocket ws) : IDisposable
    {
        public Task SendAsync<T>(string type, T payload, string? id = null) =>
            ws.SendAsync(Encoding.UTF8.GetBytes(Envelope.Serialize(type, payload, id)), WebSocketMessageType.Text, true, CancellationToken.None);

        /// <summary>Next message, skipping the agent's own pings.</summary>
        public async Task<Envelope> ReceiveAsync(TimeSpan? timeout = null, bool skipPings = true)
        {
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
            while (true)
            {
                var buffer = new byte[1 << 20];
                var total = 0;
                ValueWebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(buffer.AsMemory(total), cts.Token);
                    total += r.Count;
                } while (!r.EndOfMessage);
                if (r.MessageType == WebSocketMessageType.Close) throw new IOException("agent closed");
                var env = Envelope.Parse(Encoding.UTF8.GetString(buffer, 0, total))!;
                if (skipPings && env.Type == MessageTypes.Ping) continue;
                return env;
            }
        }

        public async Task CloseAsync()
        {
            try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); }
            catch (WebSocketException) { }
        }

        public void Dispose()
        {
            ws.Dispose();
            client.Dispose();
        }
    }
}

public sealed class HubClientTests : IDisposable
{
    private static readonly string ValidJson = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "deck.json"));
    private readonly MiniHub _hub = new();
    private readonly FakeExecutors _fake = new();
    private readonly MemoryConfigSource _source = new() { Text = ValidJson };
    private readonly StateAggregator _state = new(TimeProvider.System);
    private readonly ConfigWatcher _config;
    private readonly ActionRunner _runner;
    private string _token = "secret-token";

    public HubClientTests()
    {
        _config = new ConfigWatcher(_source, TimeProvider.System);
        _config.Reload();
        _runner = new ActionRunner(new ActionDispatcher(_fake.All, TimeProvider.System));
        _state.Update(new StatePatch { Mic = new MicState(true, true, "Mic"), Foreground = new ForegroundState("Code.exe") });
    }

    private HubClient Client() => new(() => new AgentSettings { HubUrl = _hub.Url, Token = _token }, _state, _config, _runner, "9.9.9");

    private static async Task<MiniHub.Peer> Handshake(MiniHub hub)
    {
        var peer = await hub.AcceptAsync(TimeSpan.FromSeconds(10));
        var hello = await peer.ReceiveAsync();
        Assert.Equal(MessageTypes.Hello, hello.Type);
        await peer.SendAsync(MessageTypes.Welcome, new WelcomePayload("0.1.0", 1));
        return peer;
    }

    [Fact]
    public async Task Handshake_then_config_then_full_state_then_actions_and_pings()
    {
        using var client = Client();
        var rejected = new TaskCompletionSource<string>();
        client.ConfigRejected += m => rejected.TrySetResult(m);
        client.Start();

        using var peer = await _hub.AcceptAsync(TimeSpan.FromSeconds(10));
        var hello = await peer.ReceiveAsync();
        Assert.Equal(MessageTypes.Hello, hello.Type);
        var hp = hello.PayloadAs<HelloPayload>()!;
        Assert.Equal(ClientRole.Agent, hp.Role);
        Assert.Equal("secret-token", hp.Token);
        Assert.Equal("9.9.9", hp.AgentVersion);
        Assert.Contains("audio", hp.Capabilities!);
        await peer.SendAsync(MessageTypes.Welcome, new WelcomePayload("0.1.0", 1));

        var push = await peer.ReceiveAsync();
        Assert.Equal(MessageTypes.ConfigPush, push.Type);
        Assert.Equal("home", push.PayloadAs<ConfigPushPayload>()!.Config.DefaultPage);

        var full = await peer.ReceiveAsync();
        Assert.Equal(MessageTypes.StatePatch, full.Type);
        var patch = full.PayloadAs<StatePatchPayload>()!.Patch;
        Assert.True(patch.Mic!.Muted);
        Assert.Equal("Code.exe", patch.Foreground!.Process);
        await WaitFor(() => client.Status == HubStatus.Connected);

        // hub ping → pong with the same id
        await peer.SendAsync(MessageTypes.Ping, new EmptyPayload(), "h-1");
        var pong = await peer.ReceiveAsync();
        Assert.Equal(MessageTypes.Pong, pong.Type);
        Assert.Equal("h-1", pong.Id);

        // live updates flow as patches
        _state.Update(new StatePatch { Mic = new MicState(true, false, "Mic") });
        var live = await peer.ReceiveAsync();
        Assert.False(live.PayloadAs<StatePatchPayload>()!.Patch.Mic!.Muted);

        // action → result
        await peer.SendAsync(MessageTypes.ActionInvoke, new ActionInvokePayload("inv-9", "build", KeyTriggerKind.Tap, new HotkeyAction("Ctrl+Shift+B")));
        var result = await peer.ReceiveAsync();
        Assert.Equal(MessageTypes.ActionResult, result.Type);
        Assert.Equal(new ActionResultPayload("inv-9", true), result.PayloadAs<ActionResultPayload>());
        Assert.Contains("keys:Ctrl+Shift+B", _fake.Calls);

        await peer.SendAsync(MessageTypes.ActionInvoke, new ActionInvokePayload("inv-10", "x", KeyTriggerKind.Hold, new HotkeyAction("Ctrl+Nope")));
        var bad = (await peer.ReceiveAsync()).PayloadAs<ActionResultPayload>()!;
        Assert.False(bad.Ok);
        Assert.Equal("inv-10", bad.InvocationId);

        // config rejected by the hub surfaces as an event
        await peer.SendAsync(MessageTypes.Error, new ErrorPayload(ErrorCodes.InvalidConfig, "page 'x' broken"));
        Assert.Equal("page 'x' broken", await rejected.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        // a config edit while connected is pushed (AgentHost wires Valid → PushConfig the same way)
        _config.Valid += client.PushConfig;
        _config.Reload();
        Assert.Equal(MessageTypes.ConfigPush, (await peer.ReceiveAsync()).Type);

        // unknown messages are ignored
        await peer.SendAsync("future.thing", new EmptyPayload());
        await peer.SendAsync(MessageTypes.Ping, new EmptyPayload(), "h-2");
        Assert.Equal("h-2", (await peer.ReceiveAsync()).Id);
    }

    [Fact]
    public async Task Reconnects_after_the_hub_drops_and_resends_everything()
    {
        using var client = Client();
        client.Start();
        using (var first = await Handshake(_hub))
        {
            Assert.Equal(MessageTypes.ConfigPush, (await first.ReceiveAsync()).Type);
            Assert.Equal(MessageTypes.StatePatch, (await first.ReceiveAsync()).Type);
            await first.CloseAsync();
        }
        using var second = await Handshake(_hub); // after the 1 s backoff
        Assert.Equal(MessageTypes.ConfigPush, (await second.ReceiveAsync()).Type);
        Assert.Equal(MessageTypes.StatePatch, (await second.ReceiveAsync()).Type);
    }

    [Fact]
    public async Task Reconnect_now_drops_the_socket_and_connects_again()
    {
        using var client = Client();
        client.Start();
        using (var first = await Handshake(_hub))
        {
            await first.ReceiveAsync();
            await first.ReceiveAsync();
            await WaitFor(() => client.Status == HubStatus.Connected);
            client.ReconnectNow("test");
            using var second = await Handshake(_hub);
            Assert.Equal(MessageTypes.ConfigPush, (await second.ReceiveAsync()).Type);
        }
    }

    [Fact]
    public async Task Bad_token_is_reported_and_retried()
    {
        _token = "wrong";
        using var client = Client();
        client.Start();
        using (var peer = await _hub.AcceptAsync(TimeSpan.FromSeconds(10)))
        {
            await peer.ReceiveAsync();
            await peer.SendAsync(MessageTypes.Error, new ErrorPayload(ErrorCodes.BadToken, "bad token"));
            await peer.CloseAsync();
        }
        await WaitFor(() => client.Status == HubStatus.Disconnected && client.StatusDetail == "hub rejected the token");
        using var retry = await _hub.AcceptAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(MessageTypes.Hello, (await retry.ReceiveAsync()).Type);
    }

    [Fact]
    public async Task Without_a_token_it_does_not_connect()
    {
        _token = "";
        using var client = Client();
        client.Start();
        await WaitFor(() => client.Status == HubStatus.NotConfigured);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _hub.AcceptAsync(TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public void Hello_matches_the_protocol_fixture_shape()
    {
        var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "protocol", "hello-agent.json")));
        var expected = fixture.RootElement.GetProperty("payload").GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(expected, HubClient.Capabilities);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(20);
        }
    }

    public void Dispose()
    {
        _runner.Dispose();
        _config.Dispose();
        _state.Dispose();
        _source.Dispose();
        _hub.Dispose();
    }
}
