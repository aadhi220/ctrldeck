using CtrlDeck.Agent.Audio;
using CtrlDeck.Agent.Input;
using CtrlDeck.Protocol;

namespace CtrlDeck.Agent.Actions;

/// <summary>Routes an action to the executor that performs it. Never throws: failures become ok:false.</summary>
internal sealed class ActionDispatcher(ActionExecutors executors, TimeProvider time)
{
    private const int MaxDepth = 4;

    public Task<ActionOutcome> ExecuteAsync(DeckAction action, CancellationToken ct = default) => ExecuteAsync(action, 0, ct);

    private async Task<ActionOutcome> ExecuteAsync(DeckAction action, int depth, CancellationToken ct)
    {
        try
        {
            return action switch
            {
                HotkeyAction h => executors.Input.SendChords(HotkeyParser.Parse(h.Keys)),
                TextAction t => string.IsNullOrEmpty(t.Text) ? ActionOutcome.Fail("no text") : executors.Input.SendText(t.Text),
                OpenAction o => string.IsNullOrWhiteSpace(o.Target) ? ActionOutcome.Fail("no target") : executors.Shell.Open(o.Target, o.Args),
                RunAction r => string.IsNullOrWhiteSpace(r.Command) ? ActionOutcome.Fail("no command") : await executors.Shell.RunAsync(r, ct).ConfigureAwait(false),
                MultiAction m => await RunMultiAsync(m, depth, ct).ConfigureAwait(false),
                DelayAction d => await DelayAsync(d, ct).ConfigureAwait(false),
                MediaAction me => await executors.Media.MediaAsync(me.Command, ct).ConfigureAwait(false),
                MicAction mi => executors.Audio.Mic(mi.Command),
                VolumeAction v => Volume(v),
                AudioOutputAction ao => string.IsNullOrWhiteSpace(ao.Device) ? ActionOutcome.Fail("no device") : executors.Audio.SetOutput(ao.Device),
                SystemAction s => RunSystem(s.Command),
                PageAction or BackAction => ActionOutcome.Fail("navigation is handled by the hub"),
                _ => ActionOutcome.Fail($"unsupported action '{action.GetType().Name}'"),
            };
        }
        catch (HotkeyFormatException ex)
        {
            return ActionOutcome.Fail($"bad hotkey: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            return ActionOutcome.Fail("cancelled");
        }
        catch (Exception ex)
        {
            return ActionOutcome.Fail(Short(ex.Message));
        }
    }

    private ActionOutcome Volume(VolumeAction v)
    {
        if (!VolumeTarget.TryParse(v.Target, out var target, out var error)) return ActionOutcome.Fail(error);
        if (v.Command == VolumeCommand.Set && v.Value is not (>= 0 and <= 1)) return ActionOutcome.Fail("volume set needs value 0..1");
        return executors.Audio.Volume(target, v.Command, v.Value, v.Step);
    }

    private ActionOutcome RunSystem(SystemCommand command) => command switch
    {
        SystemCommand.Lock => executors.System.Lock(),
        SystemCommand.Sleep => executors.System.Sleep(),
        SystemCommand.Screenshot => executors.Input.SendChords(HotkeyParser.Parse("Win+Shift+S")),
        SystemCommand.ShowDesktop => executors.Input.SendChords(HotkeyParser.Parse("Win+D")),
        _ => ActionOutcome.Fail($"unsupported system command '{command}'"),
    };

    private async Task<ActionOutcome> RunMultiAsync(MultiAction multi, int depth, CancellationToken ct)
    {
        if (depth >= MaxDepth) return ActionOutcome.Fail("multi nested too deep");
        if (multi.Steps.Count == 0) return ActionOutcome.Fail("multi has no steps");
        for (var i = 0; i < multi.Steps.Count; i++)
        {
            var result = await ExecuteAsync(multi.Steps[i], depth + 1, ct).ConfigureAwait(false);
            if (!result.Ok) return ActionOutcome.Fail($"step {i + 1}: {result.Message}");
        }
        return ActionOutcome.Success;
    }

    private async Task<ActionOutcome> DelayAsync(DelayAction d, CancellationToken ct)
    {
        if (d.Ms is < 0 or > 60000) return ActionOutcome.Fail("delay must be 0..60000 ms");
        if (d.Ms > 0) await Task.Delay(TimeSpan.FromMilliseconds(d.Ms), time, ct).ConfigureAwait(false);
        return ActionOutcome.Success;
    }

    internal static string Short(string message)
    {
        var line = message.Split('\n', 2)[0].Trim();
        return line.Length <= 120 ? line : line[..117] + "...";
    }
}
