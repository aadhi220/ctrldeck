using System.Text.Json;
using CtrlDeck.Protocol;
using Xunit;

namespace CtrlDeck.Protocol.Tests;

public class ConfigTests
{
    private static DeckConfig LoadSample() =>
        JsonSerializer.Deserialize<DeckConfig>(File.ReadAllText(Path.Combine("fixtures", "deck.json")), DeckJson.Options)!;

    [Fact]
    public void Sample_config_parses_and_is_valid()
    {
        var cfg = LoadSample();
        Assert.Equal("home", cfg.DefaultPage);
        Assert.Empty(ConfigValidator.Validate(cfg));
    }

    [Fact]
    public void Sample_config_round_trips()
    {
        var cfg = LoadSample();
        var json = JsonSerializer.Serialize(cfg, DeckJson.Options);
        var again = JsonSerializer.Deserialize<DeckConfig>(json, DeckJson.Options)!;
        Assert.Equal(json, JsonSerializer.Serialize(again, DeckJson.Options));
    }

    [Fact]
    public void Actions_deserialize_to_their_types()
    {
        var home = LoadSample().Pages.Single(p => p.Id == "home");
        Assert.IsType<MediaAction>(home.Keys.Single(k => k.Id == "next").Action);
        Assert.IsType<PageAction>(home.Keys.Single(k => k.Id == "devfolder").Action);
        Assert.True(home.Keys.Single(k => k.Id == "devfolder").Action!.IsHubLocal);
        var mic = home.Keys.Single(k => k.Id == "mic");
        Assert.Equal("mic.muted", mic.Toggle!.State);
        Assert.Equal(MicCommand.Mute, Assert.IsType<MicAction>(mic.Toggle.On).Command);
        Assert.IsType<SliderControl>(home.Strip![1]);
    }

    [Fact]
    public void Type_discriminator_need_not_be_first()
    {
        var a = JsonSerializer.Deserialize<DeckAction>("""{"keys":"F5","type":"hotkey"}""", DeckJson.Options);
        Assert.Equal("F5", Assert.IsType<HotkeyAction>(a).Keys);
    }

    [Fact]
    public void Validator_catches_common_mistakes()
    {
        var cfg = LoadSample();
        var home = cfg.Pages[0];
        var broken = cfg with
        {
            DefaultPage = "nope",
            Pages =
            [
                home with
                {
                    Keys =
                    [
                        .. home.Keys,
                        new Key { Id = "mic", Row = 0, Col = 0, Action = new PageAction("missing") },   // dup id + overlap + bad page
                        new Key { Id = "outside", Row = 3, Col = 0, Action = new HotkeyAction("F1") },    // off grid
                        new Key { Id = "nothing", Row = 1, Col = 4 },                                     // overlap + no action
                    ],
                },
                .. cfg.Pages.Skip(1),
            ],
        };
        var errors = ConfigValidator.Validate(broken);
        Assert.Contains(errors, e => e.Contains("defaultPage", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("duplicate key id 'mic'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("missing page 'missing'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("'outside'", StringComparison.Ordinal) && e.Contains("grid", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("'nothing'", StringComparison.Ordinal) && e.Contains("needs an action", StringComparison.Ordinal));
    }

    [Fact]
    public void Delay_only_allowed_inside_multi()
    {
        var cfg = LoadSample();
        var home = cfg.Pages[0];
        var withDelay = cfg with
        {
            Pages = [home with { Keys = [.. home.Keys.Where(k => k.Id != "lock"), new Key { Id = "lock", Row = 2, Col = 4, Action = new DelayAction(100) }] }, .. cfg.Pages.Skip(1)],
        };
        Assert.Contains(ConfigValidator.Validate(withDelay), e => e.Contains("only allowed inside multi", StringComparison.Ordinal));
    }
}

public class EnvelopeTests
{
    [Fact]
    public void Envelope_round_trip_with_typed_payload()
    {
        var json = Envelope.Serialize(MessageTypes.KeyTrigger, new KeyTriggerPayload("home", "mic", KeyTriggerKind.Hold), id: "42");
        var env = Envelope.Parse(json)!;
        Assert.Equal(1, env.V);
        Assert.Equal("key.trigger", env.Type);
        Assert.Equal("42", env.Id);
        var p = env.PayloadAs<KeyTriggerPayload>()!;
        Assert.Equal(KeyTriggerKind.Hold, p.Trigger);
        Assert.Contains("\"trigger\":\"hold\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Garbage_does_not_throw()
    {
        Assert.Null(Envelope.Parse("not json"));
        var env = Envelope.Parse("""{"v":1,"type":"hello","ts":0,"payload":{"role":42}}""")!;
        Assert.Null(env.PayloadAs<HelloPayload>());
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Protocol_fixtures_parse(string file)
    {
        var env = Envelope.Parse(File.ReadAllText(file));
        Assert.NotNull(env);
        object? payload = env!.Type switch
        {
            MessageTypes.Hello => env.PayloadAs<HelloPayload>(),
            MessageTypes.Welcome => env.PayloadAs<WelcomePayload>(),
            MessageTypes.Snapshot => env.PayloadAs<SnapshotPayload>(),
            MessageTypes.StatePatch => env.PayloadAs<StatePatchPayload>(),
            MessageTypes.ActionInvoke => env.PayloadAs<ActionInvokePayload>(),
            MessageTypes.ActionResult => env.PayloadAs<ActionResultPayload>(),
            MessageTypes.KeyTrigger => env.PayloadAs<KeyTriggerPayload>(),
            MessageTypes.ControlSet => env.PayloadAs<ControlSetPayload>(),
            MessageTypes.KeyFeedback => env.PayloadAs<KeyFeedbackPayload>(),
            _ => throw new InvalidOperationException($"no fixture mapping for {env.Type}"),
        };
        Assert.NotNull(payload);
    }

    public static TheoryData<string> Fixtures()
    {
        var d = new TheoryData<string>();
        foreach (var f in Directory.GetFiles(Path.Combine("fixtures", "protocol"), "*.json")) d.Add(f);
        return d;
    }
}

public class StateTests
{
    [Fact]
    public void Patch_replaces_whole_domains_only()
    {
        var s = new DeckState().Apply(new StatePatch { Mic = new MicState(true, true, "Headset") });
        var s2 = s.Apply(new StatePatch { Stats = new StatsState(0.5, 8, 16) });
        Assert.True(s2.Mic.Muted);
        Assert.Equal("Headset", s2.Mic.DeviceName);
        Assert.Equal(0.5, s2.Stats.CpuLoad);
    }
}
