using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using CtrlDeck.Protocol;

namespace CtrlDeck.FakeAgent;

/// <summary>One connection: handshake, config push, state ticks, action answers.</summary>
internal sealed class AgentSession(ClientWebSocket ws, Simulation sim, string configPath) : IDisposable
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    public async Task RunAsync(string token, Action onWelcome, CancellationToken quit)
    {
        await SendAsync(MessageTypes.Hello, new HelloPayload(ClientRole.Agent, token, "0.1.0-fake", Environment.MachineName + "-fake",
            ["audio", "media", "input", "foreground", "stats"]));
        var first = await ReceiveAsync(quit);
        if (first?.Type != MessageTypes.Welcome)
        {
            Console.WriteLine($"handshake failed: {first?.Type} {first?.Payload}");
            await Task.Delay(TimeSpan.FromSeconds(5), quit);
            return;
        }

        Console.WriteLine("welcome received");
        onWelcome();
        await PushConfigAsync();
        await SendAsync(MessageTypes.StatePatch, new StatePatchPayload(sim.Full()));

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(quit);
        using var watcher = WatchConfig(linked.Token);
        var ticker = TickAsync(linked.Token);
        try
        {
            while (await ReceiveAsync(linked.Token) is { } env) await HandleAsync(env);
        }
        finally
        {
            await linked.CancelAsync();
            try
            {
                await ticker;
            }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException)
            {
                // shutting down
            }
        }
    }

    private async Task PushConfigAsync()
    {
        try
        {
            var cfg = JsonSerializer.Deserialize<DeckConfig>(await File.ReadAllTextAsync(configPath), DeckJson.Options)!;
            await SendAsync(MessageTypes.ConfigPush, new ConfigPushPayload(cfg, Path.GetFullPath(configPath)));
            Console.WriteLine($"pushed config {configPath}");
        }
        catch (JsonException e)
        {
            Console.WriteLine($"config does not parse: {e.Message}");
        }
    }

    private FileSystemWatcher WatchConfig(CancellationToken ct)
    {
        var full = Path.GetFullPath(configPath);
        var w = new FileSystemWatcher(Path.GetDirectoryName(full)!, Path.GetFileName(full)) { NotifyFilter = NotifyFilters.LastWrite };
        var pending = 0;
        w.Changed += async (_, _) =>
        {
            if (Interlocked.Exchange(ref pending, 1) == 1) return;
            try
            {
                await Task.Delay(200, ct);   // editors write in bursts
                await PushConfigAsync();
            }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException)
            {
                // connection gone or file locked; next save retries
            }
            finally
            {
                Interlocked.Exchange(ref pending, 0);
            }
        };
        w.EnableRaisingEvents = true;
        return w;
    }

    private async Task TickAsync(CancellationToken ct)
    {
        var n = 0;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            n++;
            await SendAsync(MessageTypes.StatePatch, new StatePatchPayload(sim.Tick(n)));
            if (n % 5 == 0) await SendAsync(MessageTypes.Ping, new { }, $"fa-{n}");
        }
    }

    private async Task HandleAsync(Envelope env)
    {
        switch (env.Type)
        {
            case MessageTypes.Ping:
                await SendAsync(MessageTypes.Pong, new { }, env.Id);
                break;
            case MessageTypes.ConfigAccepted:
                Console.WriteLine($"config accepted, hash {env.PayloadAs<ConfigAcceptedPayload>()?.Hash}");
                break;
            case MessageTypes.Error:
                var err = env.PayloadAs<ErrorPayload>();
                Console.WriteLine($"hub error {err?.Code}: {err?.Message}");
                break;
            case MessageTypes.ActionInvoke when env.PayloadAs<ActionInvokePayload>() is { } inv:
                var json = JsonSerializer.Serialize(inv.Action, DeckJson.Options);
                Console.WriteLine($"action.invoke key={inv.KeyId} trigger={inv.Trigger} {json}");
                var fail = inv.KeyId.Contains("fail", StringComparison.OrdinalIgnoreCase);
                if (!fail && sim.Apply(inv.Action) is { } patch)
                    await SendAsync(MessageTypes.StatePatch, new StatePatchPayload(patch));
                await SendAsync(MessageTypes.ActionResult, new ActionResultPayload(inv.InvocationId, !fail, fail ? "Simulated failure" : null));
                break;
        }
    }

    private async Task SendAsync<T>(string type, T payload, string? id = null)
    {
        var bytes = Encoding.UTF8.GetBytes(Envelope.Serialize(type, payload, id));
        await _sendLock.WaitAsync();
        try
        {
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task<Envelope?> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buffer, ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, r.Count);
            if (r.EndOfMessage) return Envelope.Parse(Encoding.UTF8.GetString(ms.ToArray()));
        }
    }

    public void Dispose() => _sendLock.Dispose();
}
