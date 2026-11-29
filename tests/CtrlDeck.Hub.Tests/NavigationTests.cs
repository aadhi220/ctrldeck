using CtrlDeck.Protocol;
using Xunit;

namespace CtrlDeck.Hub.Tests;

public class NavigatorTests
{
    private static readonly DeckConfig Cfg = KeyTests.TestConfig();

    [Fact]
    public void Folders_push_and_back_pops()
    {
        var v = Navigator.Initial(Cfg);
        Assert.Equal(new View("home", [], ViewReason.Default).PageId, v.PageId);
        var dev = Navigator.Select(Cfg, v, "dev")!;
        Assert.Equal(["home"], dev.FolderStack);
        var back = Navigator.Select(Cfg, dev, Navigator.BackPageId)!;
        Assert.Equal("home", back.PageId);
        Assert.Empty(back.FolderStack);
        Assert.Equal(ViewReason.Manual, back.Reason);

        // back from a folder with no stack goes to its parent
        var direct = new View("dev", [], ViewReason.Profile);
        Assert.Equal("home", Navigator.Back(Cfg, direct).PageId);

        // a top-level page clears the stack
        Assert.Empty(Navigator.Select(Cfg, dev, "t")!.FolderStack);
        Assert.Null(Navigator.Select(Cfg, v, "missing"));
    }

    [Fact]
    public void Profiles_follow_foreground_changes_only()
    {
        var v = Navigator.Initial(Cfg);
        var code = Navigator.OnForegroundChanged(Cfg, v, "", "code.EXE")!;   // case-insensitive
        Assert.Equal("dev", code.PageId);
        Assert.Equal(ViewReason.Profile, code.Reason);

        Assert.Null(Navigator.OnForegroundChanged(Cfg, code, "Code.exe", "Code.exe"));   // not a change

        var chrome = Navigator.OnForegroundChanged(Cfg, code, "Code.exe", "chrome.exe")!;
        Assert.Equal("home", chrome.PageId);
        Assert.Equal(ViewReason.Default, chrome.Reason);

        // manual choice stays when no profile matches...
        var manual = Navigator.Select(Cfg, v, "t")!;
        Assert.Null(Navigator.OnForegroundChanged(Cfg, manual, "chrome.exe", "explorer.exe"));
        // ...but a matching profile on the next foreground change takes over
        Assert.Equal("dev", Navigator.OnForegroundChanged(Cfg, manual, "explorer.exe", "Code.exe")!.PageId);
    }

    [Fact]
    public void Reconcile_keeps_existing_page_and_resets_missing_one()
    {
        var v = new View("t", ["gone", "home"], ViewReason.Manual);
        var r = Navigator.Reconcile(Cfg, v);
        Assert.Equal("t", r.PageId);
        Assert.Equal(["home"], r.FolderStack);
        Assert.Equal("home", Navigator.Reconcile(Cfg, new View("gone", [], ViewReason.Manual)).PageId);
        Assert.Equal("home", Navigator.Reconcile(Cfg, new View("", [], ViewReason.Default)).PageId);
    }

    [Fact]
    public async Task Foreground_profile_switching_end_to_end()
    {
        await using var hub = await TestHub.StartAsync();
        await using var agent = await hub.ConnectAgentWithConfigAsync(KeyTests.TestConfig());
        var (ui, _) = await hub.ConnectUiAsync();
        await using var __ = ui;

        Task Fg(string p) => agent.SendAsync(MessageTypes.StatePatch, new StatePatchPayload(new StatePatch { Foreground = new ForegroundState(p) }));

        await Fg("Code.exe");
        var view = (await ui.ExpectAsync(MessageTypes.View)).PayloadAs<View>()!;
        Assert.Equal(("dev", ViewReason.Profile), (view.PageId, view.Reason));

        await Fg("chrome.exe");
        view = (await ui.ExpectAsync(MessageTypes.View)).PayloadAs<View>()!;
        Assert.Equal(("home", ViewReason.Default), (view.PageId, view.Reason));

        await ui.SendAsync(MessageTypes.PageSelect, new PageSelectPayload("t"));
        Assert.Equal("t", (await ui.ExpectAsync(MessageTypes.View)).PayloadAs<View>()!.PageId);
        await Fg("explorer.exe");
        await agent.SendAsync(MessageTypes.Ping, new { }, "sync");
        await agent.ExpectAsync(MessageTypes.Pong);
        Assert.Equal("t", hub.Core.View.PageId);   // manual choice stays

        // snapshot of a new UI includes the current view
        var (ui2, snap) = await hub.ConnectUiAsync();
        await using var ___ = ui2;
        Assert.Equal("t", snap.View.PageId);
    }
}
