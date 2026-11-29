using CtrlDeck.Agent.Interop;

namespace CtrlDeck.Agent.Input;

/// <summary>Turns chords and text into SendInput INPUT arrays. Pure: the scan-code lookup is injected.</summary>
internal static class InputBuilder
{
    /// <summary>Modifiers down in order, key down, key up, modifiers up in reverse order.</summary>
    public static NativeInput[] ForChord(Chord chord, Func<ushort, ushort> scanCode)
    {
        ArgumentNullException.ThrowIfNull(chord);
        ArgumentNullException.ThrowIfNull(scanCode);
        var list = new List<NativeInput>((chord.Modifiers.Count + 1) * 2);
        foreach (var m in chord.Modifiers) list.Add(KeyEvent(m, up: false, scanCode));
        if (chord.Key is { } k)
        {
            list.Add(KeyEvent(k, up: false, scanCode));
            list.Add(KeyEvent(k, up: true, scanCode));
        }
        for (var i = chord.Modifiers.Count - 1; i >= 0; i--) list.Add(KeyEvent(chord.Modifiers[i], up: true, scanCode));
        return [.. list];
    }

    /// <summary>
    /// Unicode key events for each UTF-16 unit; "\n" (and "\r\n") becomes Enter, "\t" becomes Tab,
    /// so line breaks work in terminals and editors that ignore VK_PACKET for control characters.
    /// </summary>
    public static NativeInput[] ForText(string text, Func<ushort, ushort> scanCode)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(scanCode);
        var list = new List<NativeInput>(text.Length * 2);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') continue; // "\r\n" → one Enter (from the '\n')
                c = '\n';
            }
            if (c == '\n' || c == '\t')
            {
                var vk = new VirtualKey(c == '\n' ? HotkeyParser.VkReturn : HotkeyParser.VkTab, false, c == '\n' ? "Enter" : "Tab");
                list.Add(KeyEvent(vk, up: false, scanCode));
                list.Add(KeyEvent(vk, up: true, scanCode));
                continue;
            }
            list.Add(NativeInput.Key(0, c, InputNative.KeyEventFUnicode));
            list.Add(NativeInput.Key(0, c, InputNative.KeyEventFUnicode | InputNative.KeyEventFKeyUp));
        }
        return [.. list];
    }

    private static NativeInput KeyEvent(VirtualKey key, bool up, Func<ushort, ushort> scanCode)
    {
        var flags = 0u;
        if (key.Extended) flags |= InputNative.KeyEventFExtendedKey;
        if (up) flags |= InputNative.KeyEventFKeyUp;
        return NativeInput.Key(key.Code, scanCode(key.Code), flags);
    }
}
