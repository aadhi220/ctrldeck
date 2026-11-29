using System.Text.Json;
using CtrlDeck.Protocol;

namespace CtrlDeck.Agent.Config;

/// <summary>Where deck.json comes from: a file on disk, or an in-memory source in tests.</summary>
internal interface IConfigFileSource : IDisposable
{
    string Path { get; }

    /// <summary>Raised (on any thread) whenever the file may have changed.</summary>
    event Action? Changed;

    /// <summary>Reads the whole file; throws IOException when it can't be read right now.</summary>
    string ReadAllText();
}

internal sealed record ConfigLoadResult(DeckConfig? Config, IReadOnlyList<string> Errors)
{
    public bool IsValid => Config is not null && Errors.Count == 0;
}

internal static class ConfigLoader
{
    public static ConfigLoadResult Parse(string text)
    {
        DeckConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<DeckConfig>(text, DeckJson.Options);
        }
        catch (JsonException ex)
        {
            var where = ex.LineNumber is { } line ? $" at line {line + 1}" : "";
            return new ConfigLoadResult(null, [$"JSON error{where}: {FirstSentence(ex.Message)}"]);
        }
        catch (NotSupportedException ex)
        {
            return new ConfigLoadResult(null, [$"JSON error: {FirstSentence(ex.Message)}"]);
        }
        if (config is null) return new ConfigLoadResult(null, ["config is empty"]);
        try
        {
            var errors = ConfigValidator.Validate(config);
            return new ConfigLoadResult(errors.Count == 0 ? config : null, errors);
        }
        catch (Exception ex) when (ex is NullReferenceException or ArgumentException)
        {
            // a required list given as null in the JSON gets past the deserializer
            return new ConfigLoadResult(null, [$"config is incomplete: {ex.Message}"]);
        }
    }

    private static string FirstSentence(string message)
    {
        var cut = message.IndexOf(". Path:", StringComparison.Ordinal);
        return cut > 0 ? message[..cut] : message;
    }
}

/// <summary>
/// Watches deck.json: changes are debounced (300 ms, so editors' save-to-temp-then-rename and
/// multiple write events collapse into one read), parsed and validated. A valid config goes to
/// <c>Valid</c>, anything else to <c>Invalid</c> with the errors. Unchanged text is not re-pushed
/// unless <see cref="Reload"/> forces it.
/// </summary>
internal sealed class ConfigWatcher : IDisposable
{
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);
    private const int ReadAttempts = 5;

    private readonly IConfigFileSource _source;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private ITimer? _timer;
    private string? _lastText;
    private int _readFailures;

    public ConfigWatcher(IConfigFileSource source, TimeProvider time)
    {
        _source = source;
        _time = time;
        _source.Changed += OnChanged;
    }

    public event Action<DeckConfig>? Valid;
    public event Action<IReadOnlyList<string>>? Invalid;

    /// <summary>The last config that passed validation.</summary>
    public DeckConfig? Current { get; private set; }

    public string SourceName => _source.Path;

    private void OnChanged()
    {
        lock (_gate)
        {
            _timer ??= _time.CreateTimer(_ => Load(force: false), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _timer.Change(Debounce, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Reads and validates now; pushes even when the text didn't change.</summary>
    public void Reload() => Load(force: true);

    private void Load(bool force)
    {
        string text;
        try
        {
            text = _source.ReadAllText();
            _readFailures = 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the editor may still hold the file, or it is mid-rename: try again shortly
            if (++_readFailures < ReadAttempts)
            {
                lock (_gate)
                {
                    _timer ??= _time.CreateTimer(_ => Load(force), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                    _timer.Change(Debounce, Timeout.InfiniteTimeSpan);
                }
                return;
            }
            _readFailures = 0;
            Invalid?.Invoke([$"cannot read {_source.Path}: {ex.Message}"]);
            return;
        }

        lock (_gate)
        {
            if (!force && text == _lastText) return;
            _lastText = text;
        }

        var result = ConfigLoader.Parse(text);
        if (result.IsValid)
        {
            Current = result.Config;
            Valid?.Invoke(result.Config!);
        }
        else
        {
            Invalid?.Invoke(result.Errors);
        }
    }

    public void Dispose()
    {
        _source.Changed -= OnChanged;
        lock (_gate) _timer?.Dispose();
    }
}
