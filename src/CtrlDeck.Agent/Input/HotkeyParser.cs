namespace CtrlDeck.Agent.Input;

/// <summary>A virtual key plus whether it needs KEYEVENTF_EXTENDEDKEY.</summary>
internal readonly record struct VirtualKey(ushort Code, bool Extended, string Name);

/// <summary>Modifiers held while <see cref="Key"/> is pressed. Key is null for a modifier-only chord ("Win").</summary>
internal sealed record Chord(IReadOnlyList<VirtualKey> Modifiers, VirtualKey? Key);

internal sealed class HotkeyFormatException(string message) : FormatException(message);

/// <summary>
/// Parses the PROTOCOL.md hotkey syntax: modifiers and one key joined by '+', chords
/// separated by spaces ("Ctrl+K S"), case-insensitive.
/// </summary>
internal static class HotkeyParser
{
    // virtual-key codes (winuser.h)
    public const ushort VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12, VkLWin = 0x5B, VkReturn = 0x0D, VkTab = 0x09;

    private static readonly Dictionary<string, VirtualKey> Modifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = new(VkControl, false, "Ctrl"),
        ["Control"] = new(VkControl, false, "Ctrl"),
        ["Shift"] = new(VkShift, false, "Shift"),
        ["Alt"] = new(VkMenu, false, "Alt"),
        ["Win"] = new(VkLWin, true, "Win"),
        ["Windows"] = new(VkLWin, true, "Win"),
        ["Meta"] = new(VkLWin, true, "Win"),
    };

    private static readonly Dictionary<string, VirtualKey> Keys = BuildKeys();

    private static Dictionary<string, VirtualKey> BuildKeys()
    {
        var k = new Dictionary<string, VirtualKey>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, ushort vk, bool ext = false, params string[] aliases)
        {
            k[name] = new VirtualKey(vk, ext, name);
            foreach (var a in aliases) k[a] = new VirtualKey(vk, ext, name);
        }
        for (var c = 'A'; c <= 'Z'; c++) Add(c.ToString(), c);
        for (var c = '0'; c <= '9'; c++) Add(c.ToString(), c);
        for (var i = 1; i <= 24; i++) Add($"F{i}", (ushort)(0x70 + i - 1));
        Add("Enter", VkReturn, false, "Return");
        Add("Esc", 0x1B, false, "Escape");
        Add("Tab", VkTab);
        Add("Space", 0x20);
        Add("Backspace", 0x08);
        Add("Delete", 0x2E, true, "Del");
        Add("Insert", 0x2D, true, "Ins");
        Add("Home", 0x24, true);
        Add("End", 0x23, true);
        Add("PageUp", 0x21, true, "PgUp");
        Add("PageDown", 0x22, true, "PgDn");
        Add("Up", 0x26, true);
        Add("Down", 0x28, true);
        Add("Left", 0x25, true);
        Add("Right", 0x27, true);
        Add("`", 0xC0);   // VK_OEM_3
        Add("-", 0xBD);   // VK_OEM_MINUS
        Add("=", 0xBB);   // VK_OEM_PLUS
        Add("[", 0xDB);   // VK_OEM_4
        Add("]", 0xDD);   // VK_OEM_6
        Add(";", 0xBA);   // VK_OEM_1
        Add("'", 0xDE);   // VK_OEM_7
        Add(",", 0xBC);   // VK_OEM_COMMA
        Add(".", 0xBE);   // VK_OEM_PERIOD
        Add("/", 0xBF);   // VK_OEM_2
        Add("\\", 0xDC);  // VK_OEM_5
        Add("PrintScreen", 0x2C, true, "PrtSc");
        Add("MediaPlayPause", 0xB3, true);
        Add("MediaNext", 0xB0, true);
        Add("MediaPrevious", 0xB1, true);
        Add("MediaStop", 0xB2, true);
        Add("VolumeUp", 0xAF, true);
        Add("VolumeDown", 0xAE, true);
        Add("VolumeMute", 0xAD, true);
        return k;
    }

    public static bool TryGetKey(string name, out VirtualKey key) => Keys.TryGetValue(name, out key);

    public static IReadOnlyList<Chord> Parse(string keys)
    {
        if (string.IsNullOrWhiteSpace(keys)) throw new HotkeyFormatException("empty hotkey");
        var chords = new List<Chord>();
        foreach (var token in keys.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            chords.Add(ParseChord(token));
        return chords;
    }

    private static Chord ParseChord(string token)
    {
        // "+" separates parts; a trailing "+" would mean an empty part
        var parts = token.Split('+');
        var mods = new List<VirtualKey>();
        VirtualKey? key = null;
        foreach (var part in parts)
        {
            if (part.Length == 0) throw new HotkeyFormatException($"empty key in '{token}'");
            if (Modifiers.TryGetValue(part, out var mod))
            {
                if (key is not null) throw new HotkeyFormatException($"modifier '{part}' must come before the key in '{token}'");
                if (!mods.Contains(mod)) mods.Add(mod);
            }
            else if (Keys.TryGetValue(part, out var k))
            {
                if (key is not null) throw new HotkeyFormatException($"more than one key in '{token}'");
                key = k;
            }
            else
            {
                throw new HotkeyFormatException($"unknown key '{part}'");
            }
        }
        return new Chord(mods, key);
    }
}
