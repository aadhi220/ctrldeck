using System.Text.Json;
using CtrlDeck.Agent.Actions;
using CtrlDeck.Agent.Audio;
using CtrlDeck.Agent.Input;
using CtrlDeck.Protocol;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace CtrlDeck.Agent.Tests;

/// <summary>Records every call; never touches the OS.</summary>
internal sealed class FakeExecutors : IInputExecutor, IShellExecutor, IMediaExecutor, IAudioExecutor, ISystemExecutor
{
    public List<string> Calls { get; } = [];
    public ActionOutcome Next { get; set; } = ActionOutcome.Success;
    public Exception? Throw { get; set; }
    public TaskCompletionSource<ActionOutcome>? RunGate { get; set; }

    private ActionOutcome Record(string call)
    {
        lock (Calls) Calls.Add(call);
        if (Throw is not null) throw Throw;
        return Next;
    }

    public ActionOutcome SendChords(IReadOnlyList<Chord> chords) =>
        Record("keys:" + string.Join(" ", chords.Select(c => string.Join("+", c.Modifiers.Select(m => m.Name).Concat(c.Key is { } k ? [k.Name] : [])))));
    public ActionOutcome SendText(string text) => Record($"text:{text}");
    public ActionOutcome Open(string target, string? args) => Record($"open:{target}|{args}");
    public async Task<ActionOutcome> RunAsync(RunAction run, CancellationToken ct)
    {
        var r = Record($"run:{run.Command}|{run.Shell}");
        return RunGate is null ? r : await RunGate.Task;
    }
    public Task<ActionOutcome> MediaAsync(MediaCommand command, CancellationToken ct) => Task.FromResult(Record($"media:{command}"));
    public ActionOutcome Mic(MicCommand command) => Record($"mic:{command}");
    public ActionOutcome Volume(VolumeTarget target, VolumeCommand command, double? value, double? step) =>
        Record($"volume:{target.App ?? "master"}|{command}|{value}|{step}");
    public ActionOutcome SetOutput(string device) => Record($"output:{device}");
    public ActionOutcome Lock() => Record("lock");
    public ActionOutcome Sleep() => Record("sleep");

    public ActionExecutors All => new(this, this, this, this, this);
}

public class ActionDispatcherTests
{
    private readonly FakeExecutors _fake = new();
    private readonly FakeTimeProvider _time = new();
    private ActionDispatcher Dispatcher => new(_fake.All, _time);

    public static TheoryData<DeckAction, string> Routes => new()
    {
        { new HotkeyAction("Ctrl+Shift+B"), "keys:Ctrl+Shift+B" },
        { new HotkeyAction("Ctrl+K S"), "keys:Ctrl+K S" },
        { new TextAction("git status\n"), "text:git status\n" },
        { new OpenAction("https://example.com", "-x"), "open:https://example.com|-x" },
        { new RunAction("build.cmd", Shell: RunShell.Cmd), "run:build.cmd|Cmd" },
        { new MediaAction(MediaCommand.Next), "media:Next" },
        { new MicAction(MicCommand.ToggleMute), "mic:ToggleMute" },
        { new VolumeAction("master", VolumeCommand.Up, Step: 0.1), "volume:master|Up||0.1" },
        { new VolumeAction("app:Spotify.exe", VolumeCommand.Set, 0.5), "volume:Spotify.exe|Set|0.5|" },
        { new VolumeAction("app:spotify", VolumeCommand.ToggleMute), "volume:spotify.exe|ToggleMute||" },
        { new AudioOutputAction("next"), "output:next" },
        { new SystemAction(SystemCommand.Lock), "lock" },
        { new SystemAction(SystemCommand.Sleep), "sleep" },
        { new SystemAction(SystemCommand.Screenshot), "keys:Win+Shift+S" },
        { new SystemAction(SystemCommand.ShowDesktop), "keys:Win+D" },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Each_action_type_goes_to_its_executor(DeckAction action, string expected)
    {
        var result = await Dispatcher.ExecuteAsync(action);
        Assert.True(result.Ok, result.Message);
        Assert.Equal([expected], _fake.Calls);
    }

    [Fact]
    public async Task Multi_runs_steps_in_order_and_waits_for_delays()
    {
        var multi = new MultiAction([new HotkeyAction("Ctrl+S"), new DelayAction(200), new HotkeyAction("Ctrl+Shift+B")]);
        var task = Dispatcher.ExecuteAsync(multi);
        Assert.Equal(["keys:Ctrl+S"], _fake.Calls);
        Assert.False(task.IsCompleted);

        _time.Advance(TimeSpan.FromMilliseconds(199));
        Assert.False(task.IsCompleted);
        Assert.Single(_fake.Calls);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        var result = await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(result.Ok);
        Assert.Equal(["keys:Ctrl+S", "keys:Ctrl+Shift+B"], _fake.Calls);
    }

    [Fact]
    public async Task Multi_from_the_protocol_fixture_runs()
    {
        var env = Envelope.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "protocol", "action-invoke.json")))!;
        var invoke = env.PayloadAs<ActionInvokePayload>()!;
        var task = Dispatcher.ExecuteAsync(invoke.Action);
        _time.Advance(TimeSpan.FromMilliseconds(200));
        Assert.True((await task.WaitAsync(TimeSpan.FromSeconds(5))).Ok);
        Assert.Equal(["keys:Ctrl+S", "keys:Ctrl+Shift+B"], _fake.Calls);
    }

    [Fact]
    public async Task Multi_stops_at_the_first_failing_step()
    {
        var multi = new MultiAction([new MicAction(MicCommand.Mute), new HotkeyAction("Ctrl+Nope"), new TextAction("never")]);
        var result = await Dispatcher.ExecuteAsync(multi);
        Assert.False(result.Ok);
        Assert.StartsWith("step 2: bad hotkey", result.Message, StringComparison.Ordinal);
        Assert.Equal(["mic:Mute"], _fake.Calls);
    }

    [Fact]
    public async Task Nested_multi_works_and_too_deep_fails()
    {
        var nested = new MultiAction([new MultiAction([new TextAction("x")])]);
        Assert.True((await Dispatcher.ExecuteAsync(nested)).Ok);

        DeckAction deep = new TextAction("y");
        for (var i = 0; i < 6; i++) deep = new MultiAction([deep]);
        var result = await Dispatcher.ExecuteAsync(deep);
        Assert.False(result.Ok);
        Assert.Contains("too deep", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Executor_failure_is_reported()
    {
        _fake.Next = ActionOutcome.Fail("exit code 1");
        var result = await Dispatcher.ExecuteAsync(new RunAction("false.exe"));
        Assert.Equal(new ActionOutcome(false, "exit code 1"), result);
    }

    [Fact]
    public async Task Executor_exception_becomes_ok_false_with_a_short_message()
    {
        _fake.Throw = new InvalidOperationException("device went away\nstack trace noise");
        var result = await Dispatcher.ExecuteAsync(new MicAction(MicCommand.Mute));
        Assert.False(result.Ok);
        Assert.Equal("device went away", result.Message);
    }

    [Theory]
    [InlineData("Ctrl+Bogus")]
    [InlineData("")]
    public async Task Bad_hotkey_is_ok_false_without_input(string keys)
    {
        var result = await Dispatcher.ExecuteAsync(new HotkeyAction(keys));
        Assert.False(result.Ok);
        Assert.StartsWith("bad hotkey", result.Message, StringComparison.Ordinal);
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public async Task Bad_volume_target_and_missing_set_value_fail_without_calling_audio()
    {
        Assert.False((await Dispatcher.ExecuteAsync(new VolumeAction("speakers", VolumeCommand.Up))).Ok);
        Assert.False((await Dispatcher.ExecuteAsync(new VolumeAction("master", VolumeCommand.Set))).Ok);
        Assert.False((await Dispatcher.ExecuteAsync(new VolumeAction("master", VolumeCommand.Set, 1.5))).Ok);
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public async Task Hub_local_actions_are_refused()
    {
        Assert.False((await Dispatcher.ExecuteAsync(new PageAction("dev"))).Ok);
        Assert.False((await Dispatcher.ExecuteAsync(new BackAction())).Ok);
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public async Task Empty_text_open_and_run_fail()
    {
        Assert.False((await Dispatcher.ExecuteAsync(new TextAction(""))).Ok);
        Assert.False((await Dispatcher.ExecuteAsync(new OpenAction(" "))).Ok);
        Assert.False((await Dispatcher.ExecuteAsync(new RunAction(""))).Ok);
        Assert.False((await Dispatcher.ExecuteAsync(new MultiAction([]))).Ok);
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public async Task Actions_parsed_from_json_dispatch()
    {
        var action = JsonSerializer.Deserialize<DeckAction>("""{ "type": "volume", "target": "app:Spotify.exe", "command": "down" }""", DeckJson.Options)!;
        Assert.True((await Dispatcher.ExecuteAsync(action)).Ok);
        Assert.Equal(["volume:Spotify.exe|Down||"], _fake.Calls);
    }

    [Fact]
    public void Lanes_serialize_input_and_audio()
    {
        Assert.Equal(ActionRunner.Lane.Input, ActionRunner.LaneFor(new HotkeyAction("A")));
        Assert.Equal(ActionRunner.Lane.Input, ActionRunner.LaneFor(new TextAction("a")));
        Assert.Equal(ActionRunner.Lane.Input, ActionRunner.LaneFor(new MultiAction([])));
        Assert.Equal(ActionRunner.Lane.Input, ActionRunner.LaneFor(new SystemAction(SystemCommand.Screenshot)));
        Assert.Equal(ActionRunner.Lane.Audio, ActionRunner.LaneFor(new VolumeAction("master", VolumeCommand.Up)));
        Assert.Equal(ActionRunner.Lane.Audio, ActionRunner.LaneFor(new MicAction(MicCommand.Mute)));
        Assert.Equal(ActionRunner.Lane.Free, ActionRunner.LaneFor(new RunAction("x")));
        Assert.Equal(ActionRunner.Lane.Free, ActionRunner.LaneFor(new OpenAction("x")));
    }

    [Fact]
    public async Task Runner_keeps_input_actions_in_order_while_a_run_blocks()
    {
        _fake.RunGate = new TaskCompletionSource<ActionOutcome>();
        using var runner = new ActionRunner(new ActionDispatcher(_fake.All, TimeProvider.System));
        var results = new List<string>();
        var allDone = new TaskCompletionSource();
        void Done(string name, ActionOutcome o)
        {
            lock (results)
            {
                results.Add($"{name}:{o.Ok}");
                if (results.Count == 4) allDone.TrySetResult();
            }
        }
        runner.Enqueue(new RunAction("slow.exe"), o => Done("run", o));
        for (var i = 0; i < 3; i++)
        {
            var n = i;
            runner.Enqueue(new TextAction($"t{n}"), o => Done($"t{n}", o));
        }
        await WaitUntil(() => { lock (results) return results.Count == 3; });
        Assert.Equal(["t0:True", "t1:True", "t2:True"], results);
        _fake.RunGate.SetResult(ActionOutcome.Fail("exit code 2"));
        await allDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("run:False", results[3]);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(10);
        }
    }
}
