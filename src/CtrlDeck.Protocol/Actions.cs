using System.Text.Json.Serialization;

namespace CtrlDeck.Protocol;

/// <summary>What a key does. Serialized with a "type" discriminator.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(HotkeyAction), "hotkey")]
[JsonDerivedType(typeof(OpenAction), "open")]
[JsonDerivedType(typeof(TextAction), "text")]
[JsonDerivedType(typeof(RunAction), "run")]
[JsonDerivedType(typeof(MultiAction), "multi")]
[JsonDerivedType(typeof(DelayAction), "delay")]
[JsonDerivedType(typeof(MediaAction), "media")]
[JsonDerivedType(typeof(MicAction), "mic")]
[JsonDerivedType(typeof(VolumeAction), "volume")]
[JsonDerivedType(typeof(AudioOutputAction), "audioOutput")]
[JsonDerivedType(typeof(SystemAction), "system")]
[JsonDerivedType(typeof(PageAction), "page")]
[JsonDerivedType(typeof(BackAction), "back")]
public abstract record DeckAction
{
    /// <summary>True for actions the hub handles itself (navigation); they never reach the agent.</summary>
    [JsonIgnore]
    public virtual bool IsHubLocal => false;
}

/// <summary>Key chord like "Ctrl+Shift+M", "Win+Shift+S" or a named key like "MediaPlayPause".</summary>
public sealed record HotkeyAction(string Keys) : DeckAction;

/// <summary>Opens an app, URL, folder, file or shell: URI.</summary>
public sealed record OpenAction(string Target, string? Args = null) : DeckAction;

/// <summary>Types the text into the focused window.</summary>
public sealed record TextAction(string Text) : DeckAction;

public enum RunShell { None, Cmd, Powershell }

/// <summary>Runs a command; ok = exit code 0.</summary>
public sealed record RunAction(string Command, string? Args = null, string? Cwd = null, RunShell Shell = RunShell.None, bool Hidden = true) : DeckAction;

/// <summary>Runs steps in order; DelayAction steps pause.</summary>
public sealed record MultiAction(IReadOnlyList<DeckAction> Steps) : DeckAction;

public sealed record DelayAction(int Ms) : DeckAction;

public enum MediaCommand { PlayPause, Next, Previous, Stop }

public sealed record MediaAction(MediaCommand Command) : DeckAction;

public enum MicCommand { ToggleMute, Mute, Unmute }

public sealed record MicAction(MicCommand Command) : DeckAction;

public enum VolumeCommand { Set, Up, Down, ToggleMute }

/// <summary>Target is "master" or "app:Process.exe".</summary>
public sealed record VolumeAction(string Target, VolumeCommand Command, double? Value = null, double? Step = null) : DeckAction;

/// <summary>Device is a name substring, or "next" to cycle outputs.</summary>
public sealed record AudioOutputAction(string Device) : DeckAction;

public enum SystemCommand { Lock, Sleep, Screenshot, ShowDesktop }

public sealed record SystemAction(SystemCommand Command) : DeckAction;

public sealed record PageAction(string Page) : DeckAction
{
    public override bool IsHubLocal => true;
}

public sealed record BackAction : DeckAction
{
    public override bool IsHubLocal => true;
}
