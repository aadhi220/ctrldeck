using CtrlDeck.Agent.Actions;
using CtrlDeck.Agent.Interop;

namespace CtrlDeck.Agent.Input;

/// <summary>Real keyboard input through SendInput. Only ever called for actions from the hub.</summary>
internal sealed class SendInputExecutor : IInputExecutor
{
    private static readonly TimeSpan ChordGap = TimeSpan.FromMilliseconds(25);
    private const int TextChunk = 200; // input events per SendInput call, keeps the input queue healthy

    public ActionOutcome SendChords(IReadOnlyList<Chord> chords)
    {
        ArgumentNullException.ThrowIfNull(chords);
        for (var i = 0; i < chords.Count; i++)
        {
            if (i > 0) Thread.Sleep(ChordGap);
            var inputs = InputBuilder.ForChord(chords[i], InputNative.ScanCode);
            if (InputNative.Send(inputs) != inputs.Length) return Blocked();
        }
        return ActionOutcome.Success;
    }

    public ActionOutcome SendText(string text)
    {
        var inputs = InputBuilder.ForText(text, InputNative.ScanCode);
        for (var offset = 0; offset < inputs.Length; offset += TextChunk)
        {
            var chunk = inputs.AsSpan(offset, Math.Min(TextChunk, inputs.Length - offset)).ToArray();
            if (InputNative.Send(chunk) != chunk.Length) return Blocked();
            if (offset + TextChunk < inputs.Length) Thread.Sleep(10);
        }
        return ActionOutcome.Success;
    }

    private static ActionOutcome Blocked() =>
        ActionOutcome.Fail("input blocked (is the focused window running as administrator?)");
}
