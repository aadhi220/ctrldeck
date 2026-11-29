using CtrlDeck.Protocol;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace CtrlDeck.Hub.Tests;

public class KeyTests
{
    /// <summary>Sample config plus a test page with toggles, multi-trigger keys and an app slider.</summary>
    internal static DeckConfig TestConfig()
    {
        var cfg = TestHub.SampleConfig();
        var page = new Page
        {
            Id = "t",
            Name = "Test",
            Keys =
            [
                new Key { Id = "tg", Row = 0, Col = 0, Toggle = new ToggleSpec(new HotkeyAction("F1"), new HotkeyAction("F2")) },
                new Key { Id = "tgm", Row = 0, Col = 1, Toggle = new ToggleSpec(new MicAction(MicCommand.Mute), new MicAction(MicCommand.Unmute), "mic.muted") },
                new Key { Id = "multi", Row = 0, Col = 2, Action = new HotkeyAction("A"), Hold = new HotkeyAction("C"), DoubleTap = new HotkeyAction("B") },
                new Key { Id = "holdonly", Row = 0, Col = 3, Hold = new HotkeyAction("H") },
            ],
            Strip = [new SliderControl("vol", "app:Spotify.exe", "Spotify")],
        };
        return cfg with { Pages = [.. cfg.Pages, page] };
    }

    private static async Task<(TestHub Hub, WsClient Ui, WsClient Agent)> SetupAsync(HubOptions? options = null)
    {
        var hub = await TestHub.StartAsync(options);
        var agent = await hub.ConnectAgentWithConfigAsync(TestConfig());
        var (ui, _) = await hub.ConnectUiAsync();
        return (hub, ui, agent);
    }

    private static Task Trigger(WsClient ui, string page, string key, KeyTriggerKind kind = KeyTriggerKind.Tap) =>
        ui.SendAsync(MessageTypes.KeyTrigger, new KeyTriggerPayload(page, key, kind));

    private static async Task<ActionInvokePayload> ExpectInvoke(WsClient agent) =>
        (await agent.ExpectAsync(MessageTypes.ActionInvoke)).PayloadAs<ActionInvokePayload>()!;

    private static async Task<KeyFeedbackPayload> ExpectFeedback(WsClient ui) =>
        (await ui.ExpectAsync(MessageTypes.KeyFeedback)).PayloadAs<KeyFeedbackPayload>()!;

    [Fact]
    public async Task Tap_invokes_agent_and_result_becomes_feedback()
    {
        var (hub, ui, agent) = await SetupAsync();
        await using var _ = hub;
        await Trigger(ui, "home", "next");
        var inv = await ExpectInvoke(agent);
        Assert.Equal("next", inv.KeyId);
        Assert.Equal(KeyTriggerKind.Tap, inv.Trigger);
        Assert.Equal(MediaCommand.Next, Assert.IsType<MediaAction>(inv.Action).Command);

        await agent.SendAsync(MessageTypes.ActionResult, new ActionResultPayload(inv.InvocationId, true));
        var fb = await ExpectFeedback(ui);
        Assert.Equal("next", fb.KeyId);
        Assert.True(fb.Ok);

        await Trigger(ui, "home", "lock");
        inv = await ExpectInvoke(agent);
        await agent.SendAsync(MessageTypes.ActionResult, new ActionResultPayload(inv.InvocationId, false, "denied"));
        fb = await ExpectFeedback(ui);
        Assert.False(fb.Ok);
        Assert.Equal("denied", fb.Message);
    }

    [Fact]
    public async Task Hold_and_double_tap_pick_their_actions()
    {
        var (hub, ui, agent) = await SetupAsync();
        await using var _ = hub;
        await Trigger(ui, "t", "multi", KeyTriggerKind.Hold);
        Assert.Equal("C", Assert.IsType<HotkeyAction>((await ExpectInvoke(agent)).Action).Keys);
        await Trigger(ui, "t", "multi", KeyTriggerKind.DoubleTap);
        var inv = await ExpectInvoke(agent);
        Assert.Equal("B", Assert.IsType<HotkeyAction>(inv.Action).Keys);
        Assert.Equal(KeyTriggerKind.DoubleTap, inv.Trigger);
        await Trigger(ui, "home", "lock", KeyTriggerKind.Hold);
        Assert.Equal(SystemCommand.Sleep, Assert.IsType<SystemAction>((await ExpectInvoke(agent)).Action).Command);

        await Trigger(ui, "t", "holdonly");   // no tap action
        Assert.False((await ExpectFeedback(ui)).Ok);
    }

    [Fact]
    public async Task Page_and_back_are_handled_in_the_hub()
    {
        var (hub, ui, agent) = await SetupAsync();
        await using var _ = hub;
        await Trigger(ui, "home", "devfolder");
        var view = (await ui.ExpectAsync(MessageTypes.View)).PayloadAs<View>()!;
        Assert.Equal("dev", view.PageId);
        Assert.Equal(["home"], view.FolderStack);
        Assert.Equal(ViewReason.Manual, view.Reason);

        await Trigger(ui, "dev", "back");
        view = (await ui.ExpectAsync(MessageTypes.View)).PayloadAs<View>()!;
        Assert.Equal("home", view.PageId);
        Assert.Empty(view.FolderStack);

        await ui.SendAsync(MessageTypes.PageSelect, new PageSelectPayload("t"));
        Assert.Equal("t", (await ui.ExpectAsync(MessageTypes.View)).PayloadAs<View>()!.PageId);

        var toAgent = await agent.DrainAsync(TimeSpan.FromMilliseconds(300));
        Assert.DoesNotContain(toAgent, e => e.Type == MessageTypes.ActionInvoke);
    }

    [Fact]
    public async Task Hub_tracked_toggle_flips_after_success()
    {
        var (hub, ui, agent) = await SetupAsync();
        await using var _ = hub;
        await Trigger(ui, "t", "tg");
        var inv = await ExpectInvoke(agent);
        Assert.Equal("F1", Assert.IsType<HotkeyAction>(inv.Action).Keys);   // off → on
        Assert.Empty(hub.Core.State.Toggles);                                 // not before the result
        await agent.SendAsync(MessageTypes.ActionResult, new ActionResultPayload(inv.InvocationId, true));
        var patch = await ui.ExpectAsync(MessageTypes.StatePatch, e => e.PayloadAs<StatePatchPayload>()!.Patch.Toggles is not null);
        Assert.True(patch.PayloadAs<StatePatchPayload>()!.Patch.Toggles!["tg"]);

        await Trigger(ui, "t", "tg");
        inv = await ExpectInvoke(agent);
        Assert.Equal("F2", Assert.IsType<HotkeyAction>(inv.Action).Keys);   // on → off
        await agent.SendAsync(MessageTypes.ActionResult, new ActionResultPayload(inv.InvocationId, false, "nope"));
        await ExpectFeedback(ui);
        Assert.True(hub.Core.State.Toggles["tg"]);                            // failure keeps the state
    }

    [Fact]
    public async Task State_path_toggle_reads_agent_state()
    {
        var (hub, ui, agent) = await SetupAsync();
        await using var _ = hub;
        await Trigger(ui, "t", "tgm");
        Assert.Equal(MicCommand.Mute, Assert.IsType<MicAction>((await ExpectInvoke(agent)).Action).Command);

        await agent.SendAsync(MessageTypes.StatePatch, new StatePatchPayload(new StatePatch { Mic = new MicState(true, true) }));
        await ui.ExpectAsync(MessageTypes.StatePatch, e => e.PayloadAs<StatePatchPayload>()!.Patch.Mic is not null);
        await Trigger(ui, "t", "tgm");
        Assert.Equal(MicCommand.Unmute, Assert.IsType<MicAction>((await ExpectInvoke(agent)).Action).Command);
    }

    [Fact]
    public async Task Agent_offline_gives_immediate_pc_offline()
    {
        await using var hub = await TestHub.StartAsync();
        var agent = await hub.ConnectAgentWithConfigAsync();
        await agent.DisposeAsync();
        var (ui, _) = await hub.ConnectUiAsync();
        await using var __ = ui;
        for (var i = 0; i < 50 && hub.Core.AgentOnline; i++) await Task.Delay(20);

        await Trigger(ui, "home", "next");
        var fb = await ExpectFeedback(ui);
        Assert.False(fb.Ok);
        Assert.Equal(HubCore.PcOffline, fb.Message);

        // navigation still works with the PC off
        await Trigger(ui, "home", "devfolder");
        Assert.Equal("dev", (await ui.ExpectAsync(MessageTypes.View)).PayloadAs<View>()!.PageId);
    }

    [Fact]
    public async Task Missing_result_times_out_as_no_response()
    {
        var (hub, ui, agent) = await SetupAsync(new HubOptions { ActionTimeout = TimeSpan.FromMilliseconds(200) });
        await using var _ = hub;
        await Trigger(ui, "home", "next");
        await ExpectInvoke(agent);
        var fb = await ExpectFeedback(ui);
        Assert.False(fb.Ok);
        Assert.Equal(HubCore.NoResponse, fb.Message);
    }

    [Fact]
    public async Task Control_set_throttles_and_always_sends_final()
    {
        var (hub, ui, agent) = await SetupAsync(new HubOptions { ControlInterval = TimeSpan.FromMilliseconds(100) });
        await using var _ = hub;
        var start = DateTime.UtcNow;
        for (var i = 1; i <= 30; i++)
            await ui.SendAsync(MessageTypes.ControlSet, new ControlSetPayload("t", "vol", i / 100.0, false));
        await ui.SendAsync(MessageTypes.ControlSet, new ControlSetPayload("t", "vol", 0.77, true));

        var invokes = new List<ActionInvokePayload>();
        while (true)
        {
            var inv = await ExpectInvoke(agent);
            invokes.Add(inv);
            if (inv.Action is VolumeAction { Value: 0.77 }) break;
        }

        var elapsed = DateTime.UtcNow - start;
        Assert.True(invokes.Count <= 2 + (int)(elapsed.TotalMilliseconds / 100), $"{invokes.Count} invokes in {elapsed.TotalMilliseconds} ms");
        var last = Assert.IsType<VolumeAction>(invokes[^1].Action);
        Assert.Equal("app:Spotify.exe", last.Target);
        Assert.Equal(VolumeCommand.Set, last.Command);
        Assert.Equal("vol", invokes[^1].KeyId);
        Assert.Equal(0.01, Assert.IsType<VolumeAction>(invokes[0].Action).Value);   // first one goes out at once
    }
}

public class ThrottleTests
{
    [Fact]
    public void Leading_value_immediate_then_one_per_interval_newest_wins()
    {
        var time = new FakeTimeProvider();
        var sent = new List<(double V, bool F)>();
        var gate = new object();
        using var t = new ControlThrottle(TimeSpan.FromMilliseconds(50), time, gate, (v, f) => sent.Add((v, f)));
        lock (gate)
        {
            t.Submit(0.1, false);
            t.Submit(0.2, false);
            t.Submit(0.3, false);
        }

        Assert.Equal([(0.1, false)], sent);
        time.Advance(TimeSpan.FromMilliseconds(50));
        Assert.Equal([(0.1, false), (0.3, false)], sent);
        time.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Equal(2, sent.Count);   // nothing pending → nothing sent
    }

    [Fact]
    public void Final_is_never_dropped()
    {
        var time = new FakeTimeProvider();
        var sent = new List<(double V, bool F)>();
        var gate = new object();
        using var t = new ControlThrottle(TimeSpan.FromMilliseconds(50), time, gate, (v, f) => sent.Add((v, f)));
        lock (gate)
        {
            t.Submit(0.1, false);
            t.Submit(0.5, true);
        }

        time.Advance(TimeSpan.FromMilliseconds(50));
        Assert.Equal([(0.1, false), (0.5, true)], sent);

        lock (gate)
        {
            time.Advance(TimeSpan.FromMilliseconds(10));
            t.Submit(0.6, false);
            t.Submit(0.7, true);
            t.Submit(0.8, false);   // a new drag right after release: the 0.7 final goes out first
        }

        Assert.Equal((0.7, true), sent[^1]);
        time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal((0.8, false), sent[^1]);
        Assert.Equal(4, sent.Count);
    }
}
