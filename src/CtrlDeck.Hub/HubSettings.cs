using System.Text.Json;

namespace CtrlDeck.Hub;

/// <summary>Contents of hub.json (path from CTRLDECK_HUB_CONFIG, default /etc/ctrldeck/hub.json).</summary>
public sealed record HubSettings
{
    public const string DefaultPath = "/etc/ctrldeck/hub.json";
    public const string EnvVar = "CTRLDECK_HUB_CONFIG";

    public string Listen { get; init; } = "http://127.0.0.1:7700";

    /// <summary>Shared agent token (hex). Null = agent connections are refused.</summary>
    public string? Token { get; init; }

    public string DataDir { get; init; } = "/var/lib/ctrldeck";

    /// <summary>Folder with the built deck UI; null = &lt;app dir&gt;/wwwroot.</summary>
    public string? UiDir { get; init; }

    public string ResolvedUiDir => string.IsNullOrWhiteSpace(UiDir) ? Path.Combine(AppContext.BaseDirectory, "wwwroot") : UiDir;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Loads the settings file. Never throws; problems are returned as log lines.</summary>
    public static HubSettings Load(string path, out IReadOnlyList<string> problems)
    {
        var list = new List<string>();
        problems = list;
        if (!File.Exists(path))
        {
            list.Add($"settings file '{path}' not found: using defaults, agent connections will be refused (no token)");
            return new HubSettings();
        }

        try
        {
            var s = JsonSerializer.Deserialize<HubSettings>(File.ReadAllText(path), JsonOptions) ?? new HubSettings();
            if (string.IsNullOrWhiteSpace(s.Token))
                list.Add($"settings file '{path}' has no token: agent connections will be refused");
            return s;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            list.Add($"settings file '{path}' could not be read ({e.Message}): using defaults, agent connections will be refused");
            return new HubSettings();
        }
    }
}

/// <summary>Timing knobs; the defaults are the protocol values, tests shorten them.</summary>
public sealed record HubOptions
{
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan ActionTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Minimum gap between volume invokes for one slider (20/s).</summary>
    public TimeSpan ControlInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    public TimeProvider Time { get; init; } = TimeProvider.System;
}
