using CtrlDeck.Agent.Audio;
using CtrlDeck.Agent.Input;
using CtrlDeck.Protocol;

namespace CtrlDeck.Agent.Actions;

/// <summary>Result of one action: becomes action.result { ok, message }.</summary>
internal sealed record ActionOutcome(bool Ok, string? Message = null)
{
    public static readonly ActionOutcome Success = new(true);
    public static ActionOutcome Fail(string message) => new(false, message);
}

internal interface IInputExecutor
{
    ActionOutcome SendChords(IReadOnlyList<Chord> chords);
    ActionOutcome SendText(string text);
}

internal interface IShellExecutor
{
    ActionOutcome Open(string target, string? args);
    Task<ActionOutcome> RunAsync(RunAction run, CancellationToken ct);
}

internal interface IMediaExecutor
{
    Task<ActionOutcome> MediaAsync(MediaCommand command, CancellationToken ct);
}

internal interface IAudioExecutor
{
    ActionOutcome Mic(MicCommand command);
    ActionOutcome Volume(VolumeTarget target, VolumeCommand command, double? value, double? step);
    ActionOutcome SetOutput(string device);
}

internal interface ISystemExecutor
{
    ActionOutcome Lock();
    ActionOutcome Sleep();
}

internal sealed record ActionExecutors(
    IInputExecutor Input,
    IShellExecutor Shell,
    IMediaExecutor Media,
    IAudioExecutor Audio,
    ISystemExecutor System);
