namespace CtrlDeck.Protocol;

/// <summary>
/// Everything the deck can show. Each domain is replaced as a whole by a patch
/// (no deep merge). The hub owns Hub, Agent and Toggles; the agent owns the rest.
/// </summary>
public sealed record DeckState
{
    public HubState Hub { get; init; } = new("0.0.0", 0);
    public AgentState Agent { get; init; } = new(false);
    public MicState Mic { get; init; } = new(false, false);
    public MediaState Media { get; init; } = new(false, false, CanNext: false, CanPrevious: false);
    public VolumeState Volume { get; init; } = new(new MasterVolume(0, false), []);
    public AudioDevicesState AudioDevices { get; init; } = new([], []);
    public ForegroundState Foreground { get; init; } = new("");
    public StatsState Stats { get; init; } = new(0, 0, 0);
    public IReadOnlyDictionary<string, bool> Toggles { get; init; } = new Dictionary<string, bool>();

    /// <summary>Returns a new state with every domain present in <paramref name="patch"/> replaced.</summary>
    public DeckState Apply(StatePatch patch) => this with
    {
        Hub = patch.Hub ?? Hub,
        Agent = patch.Agent ?? Agent,
        Mic = patch.Mic ?? Mic,
        Media = patch.Media ?? Media,
        Volume = patch.Volume ?? Volume,
        AudioDevices = patch.AudioDevices ?? AudioDevices,
        Foreground = patch.Foreground ?? Foreground,
        Stats = patch.Stats ?? Stats,
        Toggles = patch.Toggles ?? Toggles,
    };
}

/// <summary>Any subset of domains; null = unchanged.</summary>
public sealed record StatePatch
{
    public HubState? Hub { get; init; }
    public AgentState? Agent { get; init; }
    public MicState? Mic { get; init; }
    public MediaState? Media { get; init; }
    public VolumeState? Volume { get; init; }
    public AudioDevicesState? AudioDevices { get; init; }
    public ForegroundState? Foreground { get; init; }
    public StatsState? Stats { get; init; }
    public IReadOnlyDictionary<string, bool>? Toggles { get; init; }
}

public sealed record HubState(string Version, long UptimeSec);

public sealed record AgentState(bool Online, string? Machine = null, string? Version = null, long? LastSeen = null);

public sealed record MicState(bool Available, bool Muted, string? DeviceName = null);

public sealed record MediaState(
    bool Available,
    bool Playing,
    string? App = null,
    string? Title = null,
    string? Artist = null,
    string? Album = null,
    string? ArtDataUrl = null,
    bool CanNext = false,
    bool CanPrevious = false);

public sealed record MasterVolume(double Level, bool Muted);

public sealed record AudioSession(string Id, string App, string Name, double Level, bool Muted, string? IconDataUrl = null);

public sealed record VolumeState(MasterVolume Master, IReadOnlyList<AudioSession> Sessions);

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

public sealed record AudioDevicesState(IReadOnlyList<AudioDevice> Outputs, IReadOnlyList<AudioDevice> Inputs);

public sealed record ForegroundState(string Process, string? Title = null);

public sealed record GpuStats(string Name, double Load, double TempC, double VramUsedGb, double VramTotalGb);

public sealed record StatsState(double CpuLoad, double RamUsedGb, double RamTotalGb, GpuStats? Gpu = null);
