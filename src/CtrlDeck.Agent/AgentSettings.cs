using System.Text.Json;
using System.Text.Json.Serialization;

namespace CtrlDeck.Agent;

/// <summary>
/// agent.json. Portable mode: if agent.json sits next to the exe, that folder holds the
/// settings and logs; otherwise %LOCALAPPDATA%\CtrlDeck is used.
/// </summary>
internal sealed record AgentSettings
{
    /// <summary>e.g. ws://phone-name:7700/ws/agent (the hub's Tailscale name or address).</summary>
    public string HubUrl { get; init; } = "";
    public string Token { get; init; } = "";
    public string ConfigPath { get; init; } = Path.Combine(AppContext.BaseDirectory, "deck.json");

    /// <summary>Optional; false disables NVML polling (on Optimus laptops polling can keep the dGPU awake).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool? GpuStats { get; init; }

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Token) && !string.IsNullOrWhiteSpace(HubUrl);

    public static string DataDir { get; } = ResolveDataDir(AppContext.BaseDirectory);

    /// <summary>The exe folder when it contains agent.json (portable install), else %LOCALAPPDATA%\CtrlDeck.</summary>
    internal static string ResolveDataDir(string exeDir) =>
        File.Exists(Path.Combine(exeDir, "agent.json"))
            ? Path.TrimEndingDirectorySeparator(exeDir)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CtrlDeck");
    public static string SettingsPath => Path.Combine(DataDir, "agent.json");
    public static string LogDir => Path.Combine(DataDir, "logs");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Reads the settings; when the file is missing and <paramref name="createIfMissing"/> is set, writes the defaults.</summary>
    public static AgentSettings Load(bool createIfMissing, string? path = null)
    {
        path ??= SettingsPath;
        if (!File.Exists(path))
        {
            var defaults = new AgentSettings();
            if (createIfMissing)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(defaults, JsonOptions));
            }
            return defaults;
        }
        return JsonSerializer.Deserialize<AgentSettings>(File.ReadAllText(path), JsonOptions) ?? new AgentSettings();
    }
}
