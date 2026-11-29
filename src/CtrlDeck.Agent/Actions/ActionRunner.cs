using System.Threading.Channels;
using CtrlDeck.Agent.Util;
using CtrlDeck.Protocol;

namespace CtrlDeck.Agent.Actions;

/// <summary>
/// Runs invocations off the UI thread. Input actions (keys, text, multi, media, system) run one at a
/// time in arrival order so keystrokes never interleave; audio actions run in their own ordered lane
/// so a burst of slider values lands in order; open/run run concurrently.
/// </summary>
internal sealed class ActionRunner : IDisposable
{
    private readonly ActionDispatcher _dispatcher;
    private readonly Channel<Work> _input = Channel.CreateUnbounded<Work>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<Work> _audio = Channel.CreateUnbounded<Work>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _cts = new();

    private sealed record Work(DeckAction Action, Action<ActionOutcome> Done);

    public ActionRunner(ActionDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _ = Task.Run(() => PumpAsync(_input.Reader));
        _ = Task.Run(() => PumpAsync(_audio.Reader));
    }

    internal enum Lane { Input, Audio, Free }

    internal static Lane LaneFor(DeckAction action) => action switch
    {
        HotkeyAction or TextAction or MultiAction or MediaAction or SystemAction or DelayAction => Lane.Input,
        MicAction or VolumeAction or AudioOutputAction => Lane.Audio,
        _ => Lane.Free,
    };

    public void Enqueue(DeckAction action, Action<ActionOutcome> done)
    {
        var work = new Work(action, done);
        switch (LaneFor(action))
        {
            case Lane.Input: _input.Writer.TryWrite(work); break;
            case Lane.Audio: _audio.Writer.TryWrite(work); break;
            default: _ = Task.Run(() => RunAsync(work)); break;
        }
    }

    private async Task PumpAsync(ChannelReader<Work> reader)
    {
        try
        {
            await foreach (var work in reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
                await RunAsync(work).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RunAsync(Work work)
    {
        ActionOutcome outcome;
        try
        {
            outcome = await _dispatcher.ExecuteAsync(work.Action, _cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            outcome = ActionOutcome.Fail(ActionDispatcher.Short(ex.Message));
        }
        try
        {
            work.Done(outcome);
        }
        catch (Exception ex)
        {
            Log.Warn("action result callback failed", ex);
        }
    }

    public void Dispose()
    {
        _input.Writer.TryComplete();
        _audio.Writer.TryComplete();
        _cts.Cancel();
        _cts.Dispose();
    }
}
