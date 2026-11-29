using CtrlDeck.Agent.Audio;
using CtrlDeck.Protocol;
using Xunit;

namespace CtrlDeck.Agent.Tests;

public class VolumeTargetTests
{
    [Theory]
    [InlineData("master")]
    [InlineData("MASTER")]
    [InlineData(" master ")]
    public void Master_parses(string text)
    {
        Assert.True(VolumeTarget.TryParse(text, out var t, out _));
        Assert.True(t.IsMaster);
    }

    [Theory]
    [InlineData("app:Spotify.exe", "Spotify.exe")]
    [InlineData("APP:Spotify.exe", "Spotify.exe")]
    [InlineData("app:spotify", "spotify.exe")]
    [InlineData("app: Discord.EXE ", "Discord.EXE")]
    public void App_targets_parse(string text, string exe)
    {
        Assert.True(VolumeTarget.TryParse(text, out var t, out _));
        Assert.False(t.IsMaster);
        Assert.Equal(exe, t.App);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("speakers")]
    [InlineData("app:")]
    [InlineData("app:C:\\x\\a.exe")]
    public void Bad_targets_fail_with_a_message(string? text)
    {
        Assert.False(VolumeTarget.TryParse(text, out _, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void App_matching_is_case_insensitive()
    {
        Assert.True(VolumeTarget.TryParse("app:spotify.exe", out var t, out _));
        Assert.True(t.Matches("Spotify.exe"));
        Assert.False(t.Matches("Spotify2.exe"));
        Assert.False(VolumeTarget.Master.Matches("Spotify.exe"));
    }
}

public class VolumeMathTests
{
    [Fact]
    public void Up_and_down_use_default_step_and_clamp()
    {
        Assert.Equal(0.55, VolumeMath.Apply(0.5, false, VolumeCommand.Up, null, null).Level!.Value, 4);
        Assert.Equal(0.45, VolumeMath.Apply(0.5, false, VolumeCommand.Down, null, null).Level!.Value, 4);
        Assert.Equal(1, VolumeMath.Apply(0.98, false, VolumeCommand.Up, null, null).Level);
        Assert.Equal(0, VolumeMath.Apply(0.02, false, VolumeCommand.Down, null, null).Level);
        Assert.Equal(0.7, VolumeMath.Apply(0.5, false, VolumeCommand.Up, null, 0.2).Level!.Value, 4);
    }

    [Fact]
    public void Invalid_step_falls_back_to_default()
    {
        Assert.Equal(0.55, VolumeMath.Apply(0.5, false, VolumeCommand.Up, null, -1).Level!.Value, 4);
        Assert.Equal(0.55, VolumeMath.Apply(0.5, false, VolumeCommand.Up, null, 0).Level!.Value, 4);
    }

    [Fact]
    public void Set_clamps_and_unmutes()
    {
        var c = VolumeMath.Apply(0.2, true, VolumeCommand.Set, 0.6, null);
        Assert.Equal(0.6, c.Level);
        Assert.False(c.Muted);
        Assert.Equal(1, VolumeMath.Apply(0.2, false, VolumeCommand.Set, 3, null).Level);
        Assert.Null(VolumeMath.Apply(0.2, false, VolumeCommand.Set, 0.6, null).Muted);
        Assert.Null(VolumeMath.Apply(0.2, true, VolumeCommand.Set, 0, null).Muted); // set to 0 stays muted
    }

    [Fact]
    public void Up_unmutes_down_does_not()
    {
        Assert.False(VolumeMath.Apply(0.2, true, VolumeCommand.Up, null, null).Muted);
        Assert.Null(VolumeMath.Apply(0.2, true, VolumeCommand.Down, null, null).Muted);
    }

    [Fact]
    public void Toggle_mute_only_flips_mute()
    {
        var c = VolumeMath.Apply(0.3, false, VolumeCommand.ToggleMute, null, null);
        Assert.Null(c.Level);
        Assert.True(c.Muted);
        Assert.False(VolumeMath.Apply(0.3, true, VolumeCommand.ToggleMute, null, null).Muted);
    }

    [Fact]
    public void Set_without_value_throws() =>
        Assert.Throws<ArgumentException>(() => VolumeMath.Apply(0.3, false, VolumeCommand.Set, null, null));
}

public class AudioOutputSelectorTests
{
    private static readonly AudioDevice Speakers = new("id-s", "Speakers (Realtek(R) Audio)", false);
    private static readonly AudioDevice Buds = new("id-b", "Headphones (BT Buds)", true);
    private static readonly AudioDevice Wired = new("id-w", "Headphones (Realtek(R) Audio)", false);

    [Fact]
    public void Next_cycles_in_name_order_from_the_default()
    {
        // sorted: "Headphones (BT…)", "Headphones (Realtek…)", "Speakers…"
        Assert.Equal("id-w", AudioOutputSelector.Select([Speakers, Buds, Wired], "next", out _)!.Id);
        Assert.Equal("id-s", AudioOutputSelector.Select([Speakers, Buds with { IsDefault = false }, Wired with { IsDefault = true }], "next", out _)!.Id);
        Assert.Equal("id-b", AudioOutputSelector.Select([Speakers with { IsDefault = true }, Buds with { IsDefault = false }, Wired], "NEXT", out _)!.Id); // wraps
    }

    [Fact]
    public void Next_without_a_default_picks_the_first_and_single_device_stays()
    {
        Assert.Equal("id-b", AudioOutputSelector.Select([Speakers, Buds with { IsDefault = false }], "next", out _)!.Id);
        Assert.Equal("id-b", AudioOutputSelector.Select([Buds], "next", out _)!.Id);
    }

    [Fact]
    public void Full_cycle_visits_every_device_once()
    {
        var devices = new List<AudioDevice> { Speakers, Buds, Wired };
        var visited = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var next = AudioOutputSelector.Select(devices, "next", out _)!;
            visited.Add(next.Id);
            devices = devices.Select(d => d with { IsDefault = d.Id == next.Id }).ToList();
        }
        Assert.Equal(3, visited.Distinct().Count());
        Assert.Equal("id-b", visited[^1]);
    }

    [Theory]
    [InlineData("speakers", "id-s")]
    [InlineData("bt BUDS", "id-b")]
    [InlineData("headphones", "id-b")] // first by name order
    [InlineData("Realtek(R) Audio)", "id-w")]
    public void Substring_match_is_case_insensitive(string wanted, string id) =>
        Assert.Equal(id, AudioOutputSelector.Select([Speakers, Buds, Wired], wanted, out _)!.Id);

    [Fact]
    public void No_match_and_no_devices_report_errors()
    {
        Assert.Null(AudioOutputSelector.Select([Speakers], "hdmi", out var e1));
        Assert.Contains("hdmi", e1, StringComparison.Ordinal);
        Assert.Null(AudioOutputSelector.Select([], "next", out var e2));
        Assert.NotEmpty(e2);
        Assert.Null(AudioOutputSelector.Select([Speakers], "  ", out _));
    }
}
