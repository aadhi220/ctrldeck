using System.Net.WebSockets;
using CtrlDeck.Protocol;
using Xunit;

namespace CtrlDeck.Hub.Tests;

public class HandshakeTests
{
    [Fact]
    public async Task Healthz_and_static_ui_with_spa_fallback()
    {
        await using var hub = await TestHub.StartAsync();
        var http = hub.Server.CreateClient();
        Assert.Equal("ok", await http.GetStringAsync("/healthz"));
        Assert.Contains("<title>deck</title>", await http.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Contains("<title>deck</title>", await http.GetStringAsync("/some/client/route"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Agent_handshake_ok_marks_agent_online()
    {
        await using var hub = await TestHub.StartAsync();
        var (ui, snap) = await hub.ConnectUiAsync();
        await using var _ = ui;
        Assert.False(snap.State.Agent.Online);

        await using var agent = await hub.ConnectAgentAsync();
        var patch = await ui.ExpectAsync(MessageTypes.StatePatch, e => e.PayloadAs<StatePatchPayload>()!.Patch.Agent is not null);
        var a = patch.PayloadAs<StatePatchPayload>()!.Patch.Agent!;
        Assert.True(a.Online);
        Assert.Equal("testpc", a.Machine);
        Assert.True(hub.Core.AgentOnline);
    }

    [Fact]
    public async Task Bad_token_gets_error_and_close()
    {
        await using var hub = await TestHub.StartAsync();
        await using var c = await hub.ConnectAsync("/ws/agent");
        await c.SendAsync(MessageTypes.Hello, new HelloPayload(ClientRole.Agent, "wrong", "0.1.0", "pc"));
        var err = await c.ExpectAsync(MessageTypes.Error);
        Assert.Equal(ErrorCodes.BadToken, err.PayloadAs<ErrorPayload>()!.Code);
        Assert.Null(await c.ReceiveAsync());   // closed
        Assert.False(hub.Core.AgentOnline);
    }

    [Fact]
    public async Task No_token_configured_refuses_agents_but_serves_ui()
    {
        await using var hub = await TestHub.StartAsync(token: null);
        await using var c = await hub.ConnectAsync("/ws/agent");
        await c.SendAsync(MessageTypes.Hello, new HelloPayload(ClientRole.Agent, "anything"));
        Assert.Equal(ErrorCodes.BadToken, (await c.ExpectAsync(MessageTypes.Error)).PayloadAs<ErrorPayload>()!.Code);

        var (ui, _) = await hub.ConnectUiAsync();
        await ui.DisposeAsync();
    }

    [Fact]
    public async Task First_message_must_be_hello_and_version_checked()
    {
        await using var hub = await TestHub.StartAsync();
        await using var c1 = await hub.ConnectAsync("/ws/ui");
        await c1.SendAsync(MessageTypes.Ping, new { });
        Assert.Equal(ErrorCodes.BadHello, (await c1.ExpectAsync(MessageTypes.Error)).PayloadAs<ErrorPayload>()!.Code);

        await using var c2 = await hub.ConnectAsync("/ws/ui");
        await c2.SendRawAsync("""{"v":2,"type":"hello","ts":0,"payload":{"role":"ui"}}""");
        Assert.Equal(ErrorCodes.UnsupportedVersion, (await c2.ExpectAsync(MessageTypes.Error)).PayloadAs<ErrorPayload>()!.Code);

        await using var c3 = await hub.ConnectAsync("/ws/ui");
        await c3.SendAsync(MessageTypes.Hello, new HelloPayload(ClientRole.Agent, TestHub.Token));
        Assert.Equal(ErrorCodes.BadHello, (await c3.ExpectAsync(MessageTypes.Error)).PayloadAs<ErrorPayload>()!.Code);
    }

    [Fact]
    public async Task Snapshot_on_ui_connect_has_state_and_default_view()
    {
        await using var hub = await TestHub.StartAsync();
        var (ui, snap) = await hub.ConnectUiAsync();
        await using var _ = ui;
        Assert.Null(snap.Config);
        Assert.Equal(HubCore.Version, snap.State.Hub.Version);
        Assert.Equal(ViewReason.Default, snap.View.Reason);
    }

    [Fact]
    public async Task Ping_gets_pong_with_same_id()
    {
        await using var hub = await TestHub.StartAsync();
        var (ui, _) = await hub.ConnectUiAsync();
        await using var __ = ui;
        await ui.SendAsync(MessageTypes.Ping, new { }, id: "abc");
        var pong = await ui.ExpectAsync(MessageTypes.Pong);
        Assert.Equal("abc", pong.Id);
    }

    [Fact]
    public async Task Hub_pings_and_drops_silent_peers()
    {
        var opts = new HubOptions { PingInterval = TimeSpan.FromMilliseconds(100), IdleTimeout = TimeSpan.FromMilliseconds(600) };
        await using var hub = await TestHub.StartAsync(opts);
        var (ui, _) = await hub.ConnectUiAsync();
        await using var __ = ui;
        var ping = await ui.ExpectAsync(MessageTypes.Ping);
        Assert.NotNull(ping.Id);

        // stay silent: the hub must close us
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (await ui.ReceiveAsync() is null) break;
            }
            catch (Exception e) when (e is WebSocketException or IOException)
            {
                break;
            }
        }

        Assert.True(DateTime.UtcNow < deadline, "hub did not drop the silent peer");
    }

    [Fact]
    public async Task New_agent_replaces_old_one()
    {
        await using var hub = await TestHub.StartAsync();
        await using var first = await hub.ConnectAgentAsync();
        await using var second = await hub.ConnectAgentAsync();
        Envelope? env;
        try
        {
            do env = await first.ReceiveAsync(); while (env is not null);
        }
        catch (Exception e) when (e is WebSocketException or IOException)
        {
            // aborted counts as closed
        }

        Assert.True(hub.Core.AgentOnline);
        await second.SendAsync(MessageTypes.Ping, new { }, "x");
        Assert.Equal("x", (await second.ExpectAsync(MessageTypes.Pong)).Id);
    }
}

public class ConfigTests
{
    [Fact]
    public async Task Config_push_accepted_persisted_and_sent_to_uis()
    {
        await using var hub = await TestHub.StartAsync();
        var (ui, _) = await hub.ConnectUiAsync();
        await using var __ = ui;
        await using var agent = await hub.ConnectAgentAsync();

        var cfg = TestHub.SampleConfig();
        await agent.SendAsync(MessageTypes.ConfigPush, new ConfigPushPayload(cfg, "test"), id: "c1");
        var accepted = await agent.ExpectAsync(MessageTypes.ConfigAccepted);
        Assert.Equal(ConfigStore.Hash(cfg), accepted.PayloadAs<ConfigAcceptedPayload>()!.Hash);
        Assert.Equal(64, accepted.PayloadAs<ConfigAcceptedPayload>()!.Hash.Length);
        Assert.Equal("c1", accepted.Id);

        var snap = (await ui.ExpectAsync(MessageTypes.Snapshot)).PayloadAs<SnapshotPayload>()!;
        Assert.Equal("home", snap.Config!.DefaultPage);
        Assert.Equal("home", snap.View.PageId);
        Assert.True(File.Exists(Path.Combine(hub.DataDir, "deck.json")));
    }

    [Fact]
    public async Task Invalid_config_rejected_and_old_kept()
    {
        await using var hub = await TestHub.StartAsync();
        await using var agent = await hub.ConnectAgentWithConfigAsync();
        var goodHash = ConfigStore.Hash(hub.Core.Config!);

        var bad = TestHub.SampleConfig() with { DefaultPage = "nope" };
        await agent.SendAsync(MessageTypes.ConfigPush, new ConfigPushPayload(bad, "test"));
        var err = (await agent.ExpectAsync(MessageTypes.Error)).PayloadAs<ErrorPayload>()!;
        Assert.Equal(ErrorCodes.InvalidConfig, err.Code);
        Assert.Contains("defaultPage", err.Message, StringComparison.Ordinal);
        Assert.Equal(goodHash, ConfigStore.Hash(hub.Core.Config!));

        // unparseable config is rejected the same way
        await agent.SendRawAsync("""{"v":1,"type":"config.push","ts":0,"payload":{"config":{"pages":"x"},"source":"t"}}""");
        Assert.Equal(ErrorCodes.InvalidConfig, (await agent.ExpectAsync(MessageTypes.Error)).PayloadAs<ErrorPayload>()!.Code);
        Assert.Equal(goodHash, ConfigStore.Hash(hub.Core.Config!));
    }

    [Fact]
    public async Task Persisted_config_is_loaded_at_startup()
    {
        var dataDir = TestHub.NewTempDir();
        await using (var hub1 = await TestHub.StartAsync(dataDir: dataDir))
        {
            await using var agent = await hub1.ConnectAgentWithConfigAsync();
        }

        await using var hub2 = await TestHub.StartAsync(dataDir: dataDir);
        var (ui, snap) = await hub2.ConnectUiAsync();
        await using var _ = ui;
        Assert.NotNull(snap.Config);
        Assert.Equal("home", snap.View.PageId);
        Assert.False(snap.State.Agent.Online);
    }

    [Fact]
    public void Config_store_round_trips_atomically()
    {
        var dir = TestHub.NewTempDir();
        var store = new ConfigStore(dir, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        Assert.Null(store.Load());
        var cfg = TestHub.SampleConfig();
        Assert.True(store.Save(cfg));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
        Assert.Equal(ConfigStore.Hash(cfg), ConfigStore.Hash(store.Load()!));

        File.WriteAllText(store.FilePath, "{ broken");
        Assert.Null(store.Load());
        Directory.Delete(dir, true);
    }
}

public class StateTests
{
    [Fact]
    public async Task Agent_state_is_relayed_and_hub_domains_protected()
    {
        await using var hub = await TestHub.StartAsync();
        var (ui, _) = await hub.ConnectUiAsync();
        await using var __ = ui;
        await using var agent = await hub.ConnectAgentAsync();

        var patch = new StatePatch
        {
            Mic = new MicState(true, true, "Headset"),
            Agent = new AgentState(false),                        // not the agent's to set
            Toggles = new Dictionary<string, bool> { ["x"] = true },
        };
        await agent.SendAsync(MessageTypes.StatePatch, new StatePatchPayload(patch));
        var got = (await ui.ExpectAsync(MessageTypes.StatePatch, e => e.PayloadAs<StatePatchPayload>()!.Patch.Mic is not null))
            .PayloadAs<StatePatchPayload>()!.Patch;
        Assert.True(got.Mic!.Muted);
        Assert.Null(got.Agent);
        Assert.Null(got.Toggles);
        Assert.True(hub.Core.State.Agent.Online);
        Assert.Empty(hub.Core.State.Toggles);

        // a new UI sees it in its snapshot
        var (ui2, snap) = await hub.ConnectUiAsync();
        await using var ___ = ui2;
        Assert.Equal("Headset", snap.State.Mic.DeviceName);
    }

    [Fact]
    public async Task Agent_disconnect_sets_offline_and_keeps_other_domains()
    {
        await using var hub = await TestHub.StartAsync();
        var (ui, _) = await hub.ConnectUiAsync();
        await using var __ = ui;
        var agent = await hub.ConnectAgentAsync();
        await agent.SendAsync(MessageTypes.StatePatch, new StatePatchPayload(new StatePatch { Mic = new MicState(true, true) }));
        await ui.ExpectAsync(MessageTypes.StatePatch, e => e.PayloadAs<StatePatchPayload>()!.Patch.Mic is not null);
        await agent.DisposeAsync();

        var off = await ui.ExpectAsync(MessageTypes.StatePatch, e => e.PayloadAs<StatePatchPayload>()!.Patch.Agent is { Online: false });
        Assert.Equal("testpc", off.PayloadAs<StatePatchPayload>()!.Patch.Agent!.Machine);
        Assert.True(hub.Core.State.Mic.Muted);
    }

    [Fact]
    public async Task Album_art_is_kept_for_the_same_track_and_dropped_for_a_new_one()
    {
        await using var hub = await TestHub.StartAsync();
        await using var agent = await hub.ConnectAgentAsync();
        var (ui, _) = await hub.ConnectUiAsync();
        await using var __ = ui;

        async Task<MediaState> Push(MediaState m)
        {
            await agent.SendAsync(MessageTypes.StatePatch, new StatePatchPayload(new StatePatch { Media = m }));
            return (await ui.ExpectAsync(MessageTypes.StatePatch, e => e.PayloadAs<StatePatchPayload>()!.Patch.Media is not null))
                .PayloadAs<StatePatchPayload>()!.Patch.Media!;
        }

        const string Art = "data:image/png;base64,AAAA";
        var playing = new MediaState(true, true, "Brave.UserData.Default", "Song", "Band", ArtDataUrl: Art);
        Assert.Equal(Art, (await Push(playing)).ArtDataUrl);

        // same track, paused, no art in the patch: the hub fills it in for UIs and its own state
        var paused = await Push(playing with { Playing = false, ArtDataUrl = null });
        Assert.Equal(Art, paused.ArtDataUrl);
        Assert.Equal(Art, hub.Core.State.Media.ArtDataUrl);

        // a different track without art means no art
        var next = await Push(playing with { Title = "Other", ArtDataUrl = null });
        Assert.Null(next.ArtDataUrl);
        Assert.Null(hub.Core.State.Media.ArtDataUrl);
    }

    [Fact]
    public void Keep_art_compares_app_title_and_artist()
    {
        var cur = new MediaState(true, true, "Spotify.exe", "T", "A", ArtDataUrl: "data:x");
        Assert.Equal("data:x", HubCore.KeepArt(cur, cur with { ArtDataUrl = null })!.ArtDataUrl);
        Assert.Null(HubCore.KeepArt(cur, cur with { App = "chrome", ArtDataUrl = null })!.ArtDataUrl);
        Assert.Null(HubCore.KeepArt(cur, cur with { Artist = "B", ArtDataUrl = null })!.ArtDataUrl);
        Assert.Equal("data:new", HubCore.KeepArt(cur, cur with { ArtDataUrl = "data:new" })!.ArtDataUrl);
        Assert.Null(HubCore.KeepArt(cur, null));
    }

    [Fact]
    public void State_path_reads_nested_values()
    {
        var s = new DeckState().Apply(new StatePatch
        {
            Mic = new MicState(true, true),
            Volume = new VolumeState(new MasterVolume(0.5, false), [new AudioSession("1", "a.exe", "A", 0.3, false)]),
        });
        Assert.True(StatePath.ReadBool(s, "mic.muted"));
        Assert.False(StatePath.ReadBool(s, "mic.nope"));
        Assert.Equal(0.3, StatePath.Read(s, "volume.sessions.0.level")!.Value.GetDouble());
        Assert.Null(StatePath.Read(s, "volume.sessions.5.level"));
    }
}
