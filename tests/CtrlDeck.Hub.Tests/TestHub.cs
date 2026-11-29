using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using CtrlDeck.Protocol;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CtrlDeck.Hub.Tests;

/// <summary>A hub on a TestServer with its own temp data and UI folders.</summary>
internal sealed class TestHub : IAsyncDisposable
{
    public const string Token = "0123456789abcdef";

    private readonly bool _ownsDataDir;

    private TestHub(WebApplication app, string dataDir, string uiDir, bool ownsDataDir)
    {
        _ownsDataDir = ownsDataDir;
        App = app;
        DataDir = dataDir;
        UiDir = uiDir;
    }

    public WebApplication App { get; }
    public string DataDir { get; }
    public string UiDir { get; }
    public TestServer Server => App.GetTestServer();
    public HubCore Core => App.Services.GetRequiredService<HubCore>();

    public static async Task<TestHub> StartAsync(HubOptions? options = null, string? token = Token, string? dataDir = null)
    {
        var owns = dataDir is null;
        dataDir ??= NewTempDir();
        var uiDir = NewTempDir();
        await File.WriteAllTextAsync(Path.Combine(uiDir, "index.html"), "<!doctype html><title>deck</title>");
        var settings = new HubSettings { Token = token, DataDir = dataDir, UiDir = uiDir };
        var app = HubApp.Create(settings, options ?? new HubOptions(), b => b.WebHost.UseTestServer());
        await app.StartAsync();
        return new TestHub(app, dataDir, uiDir, owns);
    }

    public static string NewTempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "ctrldeck-hub-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    public static DeckConfig SampleConfig() =>
        JsonSerializer.Deserialize<DeckConfig>(File.ReadAllText(Path.Combine("fixtures", "deck.json")), DeckJson.Options)!;

    public async Task<WsClient> ConnectAsync(string path)
    {
        var ws = await Server.CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost" + path), CancellationToken.None);
        return new WsClient(ws);
    }

    /// <summary>UI connected and past welcome + snapshot.</summary>
    public async Task<(WsClient Client, SnapshotPayload Snapshot)> ConnectUiAsync()
    {
        var c = await ConnectAsync("/ws/ui");
        await c.SendAsync(MessageTypes.Hello, new HelloPayload(ClientRole.Ui, ClientVersion: "test", Screen: new ScreenSize(851, 393)));
        await c.ExpectAsync(MessageTypes.Welcome);
        var snap = (await c.ExpectAsync(MessageTypes.Snapshot)).PayloadAs<SnapshotPayload>()!;
        return (c, snap);
    }

    /// <summary>Agent connected and welcomed.</summary>
    public async Task<WsClient> ConnectAgentAsync(string token = Token)
    {
        var c = await ConnectAsync("/ws/agent");
        await c.SendAsync(MessageTypes.Hello, new HelloPayload(ClientRole.Agent, token, "0.1.0", "testpc", ["audio"]));
        await c.ExpectAsync(MessageTypes.Welcome);
        return c;
    }

    /// <summary>Agent connected with the sample (or given) config accepted.</summary>
    public async Task<WsClient> ConnectAgentWithConfigAsync(DeckConfig? config = null)
    {
        var agent = await ConnectAgentAsync();
        await agent.SendAsync(MessageTypes.ConfigPush, new ConfigPushPayload(config ?? SampleConfig(), "test"));
        await agent.ExpectAsync(MessageTypes.ConfigAccepted);
        return agent;
    }

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync();
        await App.DisposeAsync();
        if (_ownsDataDir) TryDelete(DataDir);
        TryDelete(UiDir);
    }

    private static void TryDelete(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
            // temp folder; leftovers are harmless
        }
    }
}

/// <summary>Test-side WebSocket with typed send and "wait for message type" receive.</summary>
internal sealed class WsClient(WebSocket ws) : IAsyncDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    public WebSocket Socket => ws;

    public Task SendAsync<T>(string type, T payload, string? id = null) => SendRawAsync(Envelope.Serialize(type, payload, id));

    public Task SendRawAsync(string json) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>Next message; null when the socket closed.</summary>
    public async Task<Envelope?> ReceiveAsync(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? DefaultTimeout);
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buffer, cts.Token);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, r.Count);
            if (r.EndOfMessage) return Envelope.Parse(Encoding.UTF8.GetString(ms.ToArray()));
        }
    }

    /// <summary>Skips other messages (pings, state) until one of <paramref name="type"/> matching the filter arrives.</summary>
    public async Task<Envelope> ExpectAsync(string type, Func<Envelope, bool>? match = null, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? DefaultTimeout);
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) throw new TimeoutException($"no '{type}' message in time");
            Envelope? env;
            try
            {
                env = await ReceiveAsync(left);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"no '{type}' message in time");
            }

            if (env is null) throw new InvalidOperationException($"socket closed while waiting for '{type}'");
            if (env.Type == type && (match is null || match(env))) return env;
        }
    }

    /// <summary>Collects every message for a while (for "nothing arrives" checks).</summary>
    public async Task<List<Envelope>> DrainAsync(TimeSpan duration)
    {
        var list = new List<Envelope>();
        var deadline = DateTime.UtcNow + duration;
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return list;
            try
            {
                var env = await ReceiveAsync(left);
                if (env is null) return list;
                list.Add(env);
            }
            catch (OperationCanceledException)
            {
                return list;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (ws.State == WebSocketState.Open)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException)
        {
            // already gone
        }

        ws.Dispose();
    }
}
