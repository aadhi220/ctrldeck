using System.Runtime.InteropServices;
using CtrlDeck.Agent.Input;
using CtrlDeck.Agent.Interop;
using Xunit;

namespace CtrlDeck.Agent.Tests;

public class HotkeyParserTests
{
    [Fact]
    public void Parses_chord_with_modifiers()
    {
        var chords = HotkeyParser.Parse("Ctrl+Shift+M");
        var c = Assert.Single(chords);
        Assert.Equal(["Ctrl", "Shift"], c.Modifiers.Select(m => m.Name));
        Assert.Equal((ushort)'M', c.Key!.Value.Code);
    }

    [Fact]
    public void Parses_space_separated_sequence()
    {
        var chords = HotkeyParser.Parse("Ctrl+K S");
        Assert.Equal(2, chords.Count);
        Assert.Equal("Ctrl", Assert.Single(chords[0].Modifiers).Name);
        Assert.Equal((ushort)'K', chords[0].Key!.Value.Code);
        Assert.Empty(chords[1].Modifiers);
        Assert.Equal((ushort)'S', chords[1].Key!.Value.Code);
    }

    [Theory]
    [InlineData("ctrl+shift+b")]
    [InlineData("CTRL+SHIFT+B")]
    [InlineData("Ctrl+Shift+b")]
    public void Matching_is_case_insensitive(string keys)
    {
        var c = Assert.Single(HotkeyParser.Parse(keys));
        Assert.Equal(2, c.Modifiers.Count);
        Assert.Equal((ushort)'B', c.Key!.Value.Code);
    }

    [Theory]
    [InlineData("F5", 0x74, false)]
    [InlineData("F24", 0x87, false)]
    [InlineData("Enter", 0x0D, false)]
    [InlineData("Esc", 0x1B, false)]
    [InlineData("Tab", 0x09, false)]
    [InlineData("Space", 0x20, false)]
    [InlineData("Backspace", 0x08, false)]
    [InlineData("Delete", 0x2E, true)]
    [InlineData("Home", 0x24, true)]
    [InlineData("End", 0x23, true)]
    [InlineData("PageUp", 0x21, true)]
    [InlineData("PageDown", 0x22, true)]
    [InlineData("Up", 0x26, true)]
    [InlineData("Down", 0x28, true)]
    [InlineData("Left", 0x25, true)]
    [InlineData("Right", 0x27, true)]
    [InlineData("`", 0xC0, false)]
    [InlineData("-", 0xBD, false)]
    [InlineData("=", 0xBB, false)]
    [InlineData("[", 0xDB, false)]
    [InlineData("]", 0xDD, false)]
    [InlineData(";", 0xBA, false)]
    [InlineData("'", 0xDE, false)]
    [InlineData(",", 0xBC, false)]
    [InlineData(".", 0xBE, false)]
    [InlineData("/", 0xBF, false)]
    [InlineData("\\", 0xDC, false)]
    [InlineData("PrintScreen", 0x2C, true)]
    [InlineData("MediaPlayPause", 0xB3, true)]
    [InlineData("MediaNext", 0xB0, true)]
    [InlineData("MediaPrevious", 0xB1, true)]
    [InlineData("VolumeUp", 0xAF, true)]
    [InlineData("VolumeDown", 0xAE, true)]
    [InlineData("VolumeMute", 0xAD, true)]
    [InlineData("0", 0x30, false)]
    [InlineData("9", 0x39, false)]
    [InlineData("a", 0x41, false)]
    public void Named_keys_map_to_virtual_keys(string keys, int vk, bool extended)
    {
        var c = Assert.Single(HotkeyParser.Parse(keys));
        Assert.Empty(c.Modifiers);
        Assert.Equal(vk, c.Key!.Value.Code);
        Assert.Equal(extended, c.Key.Value.Extended);
    }

    [Fact]
    public void Backtick_and_minus_work_after_modifiers()
    {
        Assert.Equal(0xC0, Assert.Single(HotkeyParser.Parse("Ctrl+`")).Key!.Value.Code);
        Assert.Equal(0xBD, Assert.Single(HotkeyParser.Parse("Ctrl+-")).Key!.Value.Code);
        Assert.Equal(0xBB, Assert.Single(HotkeyParser.Parse("Ctrl+=")).Key!.Value.Code);
    }

    [Fact]
    public void Win_is_extended_and_modifier_only_chord_is_allowed()
    {
        var c = Assert.Single(HotkeyParser.Parse("Win+Shift+S"));
        Assert.True(c.Modifiers[0].Extended);
        Assert.Equal(HotkeyParser.VkLWin, c.Modifiers[0].Code);
        var win = Assert.Single(HotkeyParser.Parse("Win"));
        Assert.Null(win.Key);
        Assert.Single(win.Modifiers);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+")]
    [InlineData("+A")]
    [InlineData("Ctrl++")]
    [InlineData("Ctrl+Foo")]
    [InlineData("A+B")]
    [InlineData("A+Ctrl")]
    [InlineData("Ctrl+K Bogus")]
    public void Bad_hotkeys_throw(string keys) =>
        Assert.Throws<HotkeyFormatException>(() => HotkeyParser.Parse(keys));

    [Fact]
    public void Duplicate_modifiers_collapse()
    {
        var c = Assert.Single(HotkeyParser.Parse("Ctrl+ctrl+A"));
        Assert.Single(c.Modifiers);
    }
}

public class InputBuilderTests
{
    private static ushort FakeScan(ushort vk) => (ushort)(vk + 1000);

    [Fact]
    public void Native_input_struct_matches_x64_layout() =>
        Assert.Equal(IntPtr.Size == 8 ? 40 : 28, Marshal.SizeOf<NativeInput>());

    [Fact]
    public void Chord_presses_modifiers_then_key_and_releases_in_reverse()
    {
        var chord = Assert.Single(HotkeyParser.Parse("Ctrl+Shift+B"));
        var inputs = InputBuilder.ForChord(chord, FakeScan);
        Assert.Equal(6, inputs.Length);
        Assert.All(inputs, i => Assert.Equal(NativeInput.TypeKeyboard, i.Type));
        var seq = inputs.Select(i => (i.U.Ki.WVk, Up: (i.U.Ki.DwFlags & InputNative.KeyEventFKeyUp) != 0)).ToArray();
        Assert.Equal(new[]
        {
            ((ushort)0x11, false), ((ushort)0x10, false), ((ushort)'B', false),
            ((ushort)'B', true), ((ushort)0x10, true), ((ushort)0x11, true),
        }, seq);
        Assert.All(inputs, i => Assert.Equal(i.U.Ki.WVk + 1000, i.U.Ki.WScan));
    }

    [Fact]
    public void Extended_keys_get_the_extended_flag()
    {
        var inputs = InputBuilder.ForChord(Assert.Single(HotkeyParser.Parse("Win+Left")), FakeScan);
        Assert.All(inputs, i => Assert.NotEqual(0u, i.U.Ki.DwFlags & InputNative.KeyEventFExtendedKey));
        var plain = InputBuilder.ForChord(Assert.Single(HotkeyParser.Parse("Ctrl+S")), FakeScan);
        Assert.All(plain, i => Assert.Equal(0u, i.U.Ki.DwFlags & InputNative.KeyEventFExtendedKey));
    }

    [Fact]
    public void Media_key_is_a_single_press_and_release()
    {
        var inputs = InputBuilder.ForChord(Assert.Single(HotkeyParser.Parse("MediaPlayPause")), FakeScan);
        Assert.Equal(2, inputs.Length);
        Assert.Equal(InputNative.KeyEventFExtendedKey, inputs[0].U.Ki.DwFlags);
        Assert.Equal(InputNative.KeyEventFExtendedKey | InputNative.KeyEventFKeyUp, inputs[1].U.Ki.DwFlags);
    }

    [Fact]
    public void Modifier_only_chord_presses_and_releases_it()
    {
        var inputs = InputBuilder.ForChord(Assert.Single(HotkeyParser.Parse("Win")), FakeScan);
        Assert.Equal(2, inputs.Length);
        Assert.Equal(HotkeyParser.VkLWin, inputs[0].U.Ki.WVk);
    }

    [Fact]
    public void Text_uses_unicode_events()
    {
        var inputs = InputBuilder.ForText("hé€", FakeScan);
        Assert.Equal(6, inputs.Length);
        Assert.All(inputs, i => Assert.Equal(0, i.U.Ki.WVk));
        Assert.All(inputs, i => Assert.NotEqual(0u, i.U.Ki.DwFlags & InputNative.KeyEventFUnicode));
        Assert.Equal(new ushort[] { 'h', 'h', 'é', 'é', '€', '€' }, inputs.Select(i => i.U.Ki.WScan));
        Assert.Equal(InputNative.KeyEventFUnicode | InputNative.KeyEventFKeyUp, inputs[1].U.Ki.DwFlags);
    }

    [Fact]
    public void Newline_becomes_enter_and_crlf_is_one_enter()
    {
        var inputs = InputBuilder.ForText("a\nb\r\n", FakeScan);
        // a, Enter, b, Enter → 8 events
        Assert.Equal(8, inputs.Length);
        Assert.Equal(HotkeyParser.VkReturn, inputs[2].U.Ki.WVk);
        Assert.Equal(0u, inputs[2].U.Ki.DwFlags & InputNative.KeyEventFUnicode);
        Assert.Equal(HotkeyParser.VkReturn, inputs[6].U.Ki.WVk);
        Assert.Equal(HotkeyParser.VkReturn, inputs[7].U.Ki.WVk);
        Assert.NotEqual(0u, inputs[7].U.Ki.DwFlags & InputNative.KeyEventFKeyUp);
    }

    [Fact]
    public void Tab_becomes_tab_key_and_surrogates_pass_through()
    {
        var inputs = InputBuilder.ForText("\t😀", FakeScan);
        Assert.Equal(HotkeyParser.VkTab, inputs[0].U.Ki.WVk);
        Assert.Equal(6, inputs.Length); // tab down/up + two UTF-16 units down/up
        Assert.True(char.IsHighSurrogate((char)inputs[2].U.Ki.WScan));
        Assert.True(char.IsLowSurrogate((char)inputs[4].U.Ki.WScan));
    }
}
