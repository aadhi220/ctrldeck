using System.Text.Json;
using System.Text.Json.Nodes;
using CtrlDeck.Agent.Actions;
using CtrlDeck.Agent.Audio;
using CtrlDeck.Agent.Config;
using CtrlDeck.Agent.Input;
using CtrlDeck.Agent.Interop;
using CtrlDeck.Agent.Media;
using CtrlDeck.Agent.State;
using CtrlDeck.Agent.Stats;
using CtrlDeck.Protocol;

namespace CtrlDeck.Agent;

/// <summary>
/// <c>CtrlDeck.Agent.exe --diagnose [out.json]</c>: reads the current state once (mic, volume and
/// sessions, devices, media, foreground, stats) and prints it, without connecting or acting.
/// </summary>
internal static class Diagnose
{
    public static int Run(string[] args)
    {
        Win32.AttachConsole(Win32.AttachParentProcess); // WinExe: print into the calling terminal
        var outFile = args.SkipWhile(a => !a.Equals("--diagnose", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault();
        try
        {
            var json = Task.Run(CollectAsync).GetAwaiter().GetResult();
            if (outFile is not null) File.WriteAllText(outFile, json);
            Console.Out.WriteLine(json);
            Console.Out.Flush();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"diagnose failed: {ex}");
            return 1;
        }
    }

    private static async Task<string> CollectAsync()
    {
        var settings = AgentSettings.Load(createIfMissing: false);
        using var state = new StateAggregator(TimeProvider.System);
        var publish = state.Update;

        using var audio = new AudioService(publish);
        audio.Start();
        using var media = new MediaService(publish, new NoInput());
        var mediaStart = media.StartAsync();
        using var stats = new StatsService(settings.GpuStats ?? true);
        await Task.Delay(1000).ConfigureAwait(false); // CPU load needs two samples
        publish(new StatePatch { Stats = stats.Sample(), Foreground = ForegroundWatcher.Read() });
        await Task.WhenAny(Task.WhenAll(audio.FirstRefresh, mediaStart), Task.Delay(5000)).ConfigureAwait(false);
        await Task.Delay(300).ConfigureAwait(false); // late thumbnail / session events

        var snapshot = JsonSerializer.SerializeToNode(state.Current, DeckJson.Options)!.AsObject();
        Shorten(snapshot);

        string configSummary;
        try
        {
            var result = ConfigLoader.Parse(File.ReadAllText(settings.ConfigPath));
            configSummary = result.IsValid ? $"valid ({result.Config!.Pages.Count} pages)" : "invalid: " + string.Join("; ", result.Errors.Take(5));
        }
        catch (IOException ex)
        {
            configSummary = $"unreadable: {ex.Message}";
        }

        var root = new JsonObject
        {
            ["agentVersion"] = AgentHost.AgentVersion(),
            ["machine"] = Environment.MachineName,
            ["hubUrl"] = settings.HubUrl,
            ["tokenSet"] = settings.IsConfigured,
            ["configPath"] = settings.ConfigPath,
            ["config"] = configSummary,
            ["state"] = snapshot,
        };
        return root.ToJsonString(DeckJson.Indented);
    }

    /// <summary>Keeps the printout readable: data URLs summarized, window titles cut to 60 chars.</summary>
    private static void Shorten(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, value) in o.ToList())
                {
                    if (value is JsonValue v && v.TryGetValue<string>(out var s))
                    {
                        if (s.StartsWith("data:", StringComparison.Ordinal)) o[key] = $"{s[..Math.Min(30, s.Length)]}… ({s.Length} chars)";
                        else if (key == "title" && s.Length > 60) o[key] = s[..57] + "...";
                    }
                    else
                    {
                        Shorten(value);
                    }
                }
                break;
            case JsonArray a:
                foreach (var item in a) Shorten(item);
                break;
        }
    }

    /// <summary>Diagnose never sends input.</summary>
    private sealed class NoInput : IInputExecutor
    {
        public ActionOutcome SendChords(IReadOnlyList<Chord> chords) => ActionOutcome.Fail("diagnose mode");
        public ActionOutcome SendText(string text) => ActionOutcome.Fail("diagnose mode");
    }
}
