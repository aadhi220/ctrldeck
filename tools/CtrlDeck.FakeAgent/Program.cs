using System.Net.WebSockets;
using CtrlDeck.FakeAgent;

// Pretends to be the PC agent so the deck UI can be tried in a desktop browser.
//   dotnet run --project tools/CtrlDeck.FakeAgent -- --hub ws://127.0.0.1:7700 --token <hex> [--config config/deck.json]
// Answers every action.invoke with ok, except keys whose id contains "fail".

var hub = Arg("--hub") ?? "ws://127.0.0.1:7700";
var token = Arg("--token") ?? Environment.GetEnvironmentVariable("CTRLDECK_TOKEN");
var configPath = Arg("--config") ?? FindConfig();
if (string.IsNullOrWhiteSpace(token))
{
    Console.Error.WriteLine("usage: CtrlDeck.FakeAgent --hub ws://127.0.0.1:7700 --token <hex> [--config path/to/deck.json]");
    return 2;
}

if (configPath is null || !File.Exists(configPath))
{
    Console.Error.WriteLine($"config not found ({configPath ?? "pass --config"})");
    return 2;
}

using var quit = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    quit.Cancel();
};

var sim = new Simulation();
var backoff = TimeSpan.FromSeconds(1);
while (!quit.IsCancellationRequested)
{
    try
    {
        using var ws = new ClientWebSocket();
        var uri = new Uri(hub.TrimEnd('/') + "/ws/agent");
        Console.WriteLine($"connecting to {uri} …");
        await ws.ConnectAsync(uri, quit.Token);
        using var session = new AgentSession(ws, sim, configPath);
        await session.RunAsync(token, () => backoff = TimeSpan.FromSeconds(1), quit.Token);
        Console.WriteLine("disconnected");
    }
    catch (Exception e) when (e is WebSocketException or IOException or HttpRequestException)
    {
        Console.WriteLine($"connection failed: {e.Message}");
    }
    catch (OperationCanceledException) when (quit.IsCancellationRequested)
    {
        break;
    }

    try
    {
        await Task.Delay(backoff, quit.Token);
    }
    catch (OperationCanceledException)
    {
        break;
    }

    backoff = TimeSpan.FromSeconds(Math.Min(15, backoff.TotalSeconds * 2));
}

return 0;

string? Arg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

static string? FindConfig()
{
    for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d is not null; d = d.Parent)
    {
        var f = Path.Combine(d.FullName, "config", "deck.json");
        if (File.Exists(f)) return f;
    }

    return null;
}
