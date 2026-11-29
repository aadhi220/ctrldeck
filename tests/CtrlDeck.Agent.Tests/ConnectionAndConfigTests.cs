using CtrlDeck.Agent.Actions;
using CtrlDeck.Agent.Config;
using CtrlDeck.Agent.Connection;
using CtrlDeck.Protocol;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace CtrlDeck.Agent.Tests;

public class BackoffTests
{
    [Fact]
    public void Doubles_from_one_second_and_caps_at_fifteen()
    {
        var b = new Backoff();
        var seq = Enumerable.Range(0, 8).Select(_ => b.Next().TotalSeconds).ToArray();
        Assert.Equal(new double[] { 1, 2, 4, 8, 15, 15, 15, 15 }, seq);
    }

    [Fact]
    public void Reset_starts_over()
    {
        var b = new Backoff();
        b.Next();
        b.Next();
        b.Next();
        b.Reset();
        Assert.Equal(TimeSpan.FromSeconds(1), b.Next());
        Assert.Equal(TimeSpan.FromSeconds(2), b.Next());
    }
}

internal sealed class MemoryConfigSource : IConfigFileSource
{
    public string Path => "memory://deck.json";
    public string Text { get; set; } = "";
    public int FailReads { get; set; }
    public int Reads { get; private set; }
    public event Action? Changed;

    public void Write(string text)
    {
        Text = text;
        Changed?.Invoke();
    }

    public void Touch() => Changed?.Invoke();

    public string ReadAllText()
    {
        Reads++;
        if (FailReads > 0)
        {
            FailReads--;
            throw new IOException("file is locked");
        }
        return Text;
    }

    public void Dispose() { }
}

public sealed class ConfigWatcherTests : IDisposable
{
    private static readonly string ValidJson = File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "fixtures", "deck.json"));

    private readonly FakeTimeProvider _time = new();
    private readonly MemoryConfigSource _source = new();
    private readonly List<DeckConfig> _pushed = [];
    private readonly List<IReadOnlyList<string>> _errors = [];

    public void Dispose() => _source.Dispose();

    private ConfigWatcher Create()
    {
        var w = new ConfigWatcher(_source, _time);
        w.Valid += _pushed.Add;
        w.Invalid += _errors.Add;
        return w;
    }

    [Fact]
    public void Burst_of_changes_is_debounced_into_one_push()
    {
        using var w = Create();
        _source.Write(ValidJson);
        _time.Advance(TimeSpan.FromMilliseconds(100));
        _source.Touch();
        _time.Advance(TimeSpan.FromMilliseconds(100));
        _source.Touch();
        _time.Advance(TimeSpan.FromMilliseconds(299));
        Assert.Empty(_pushed);
        Assert.Equal(0, _source.Reads);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Single(_pushed);
        Assert.Equal(1, _source.Reads);
        Assert.Equal("home", w.Current!.DefaultPage);
    }

    [Fact]
    public void Unchanged_text_is_not_pushed_again_but_reload_forces()
    {
        using var w = Create();
        _source.Write(ValidJson);
        _time.Advance(ConfigWatcher.Debounce);
        _source.Touch();
        _time.Advance(ConfigWatcher.Debounce);
        Assert.Single(_pushed);

        w.Reload();
        Assert.Equal(2, _pushed.Count);
    }

    [Fact]
    public void Parse_error_reports_and_keeps_the_last_good_config()
    {
        using var w = Create();
        _source.Write(ValidJson);
        _time.Advance(ConfigWatcher.Debounce);
        _source.Write("{ \"version\": 1, \"pages\": [ ");
        _time.Advance(ConfigWatcher.Debounce);

        Assert.Single(_pushed);
        var errors = Assert.Single(_errors);
        Assert.StartsWith("JSON error", errors[0], StringComparison.Ordinal);
        Assert.NotNull(w.Current);
    }

    [Fact]
    public void Validation_errors_are_reported_not_pushed()
    {
        using var w = Create();
        var bad = ValidJson.Replace("\"defaultPage\": \"home\"", "\"defaultPage\": \"nowhere\"", StringComparison.Ordinal);
        _source.Write(bad);
        _time.Advance(ConfigWatcher.Debounce);
        Assert.Empty(_pushed);
        Assert.Contains(Assert.Single(_errors), e => e.Contains("nowhere", StringComparison.Ordinal));
        Assert.Null(w.Current);
    }

    [Fact]
    public void Locked_file_is_retried()
    {
        using var w = Create();
        _source.FailReads = 2;
        _source.Write(ValidJson);
        _time.Advance(ConfigWatcher.Debounce);
        Assert.Empty(_pushed);
        _time.Advance(ConfigWatcher.Debounce);
        _time.Advance(ConfigWatcher.Debounce);
        Assert.Single(_pushed);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Persistently_unreadable_file_reports_an_error()
    {
        using var w = Create();
        _source.FailReads = 100;
        _source.Write(ValidJson);
        for (var i = 0; i < 6; i++) _time.Advance(ConfigWatcher.Debounce);
        Assert.Empty(_pushed);
        Assert.Contains("cannot read", Assert.Single(_errors)[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{ \"version\": 1 }")]
    [InlineData("{ \"version\": 1, \"defaultPage\": \"a\", \"pages\": [ { \"id\": \"a\", \"name\": \"A\", \"keys\": [ { \"id\": \"k\", \"row\": 0, \"col\": 0, \"action\": { \"type\": \"teleport\" } } ] } ] }")]
    [InlineData("{ \"version\": 2, \"defaultPage\": \"a\", \"pages\": [ { \"id\": \"a\", \"name\": \"A\" } ] }")]
    public void Loader_rejects_bad_configs(string text)
    {
        var r = ConfigLoader.Parse(text);
        Assert.False(r.IsValid);
        Assert.NotEmpty(r.Errors);
    }

    [Fact]
    public void Loader_accepts_the_repo_config() => Assert.True(ConfigLoader.Parse(ValidJson).IsValid);
}

public class ShellExecutorTests
{
    [Fact]
    public void Run_without_shell_starts_the_command_directly()
    {
        var psi = ShellExecutor.BuildStartInfo(new RunAction("git.exe", "status", @"C:\repo"));
        Assert.Equal("git.exe", psi.FileName);
        Assert.Equal("status", psi.Arguments);
        Assert.Equal(@"C:\repo", psi.WorkingDirectory);
        Assert.False(psi.UseShellExecute);
        Assert.True(psi.CreateNoWindow);
        Assert.True(psi.RedirectStandardError);
    }

    [Fact]
    public void Cmd_and_powershell_wrap_the_command()
    {
        var cmd = ShellExecutor.BuildStartInfo(new RunAction("echo hi", "there", Shell: RunShell.Cmd));
        Assert.Equal("cmd.exe", cmd.FileName);
        Assert.Equal("/d /s /c \"echo hi there\"", cmd.Arguments);

        var ps = ShellExecutor.BuildStartInfo(new RunAction("Get-Date", Shell: RunShell.Powershell, Hidden: false));
        Assert.Equal("powershell.exe", ps.FileName);
        Assert.Equal("-NoProfile -NonInteractive -Command Get-Date", ps.Arguments);
        Assert.False(ps.CreateNoWindow);
        Assert.False(ps.RedirectStandardError);
    }

    [Fact]
    public void Short_message_keeps_the_first_line_and_caps_length()
    {
        Assert.Equal("first", ActionDispatcher.Short("first\nsecond"));
        Assert.Equal(120, ActionDispatcher.Short(new string('x', 500)).Length);
    }
}
