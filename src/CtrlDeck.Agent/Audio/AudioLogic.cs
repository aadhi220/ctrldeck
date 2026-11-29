using CtrlDeck.Protocol;

namespace CtrlDeck.Agent.Audio;

/// <summary>"master" or "app:Process.exe".</summary>
internal sealed record VolumeTarget(string? App)
{
    public static readonly VolumeTarget Master = new((string?)null);

    public bool IsMaster => App is null;

    /// <summary>Parses a volume/slider target. "app:" is case-insensitive and ".exe" is added when missing.</summary>
    public static bool TryParse(string? text, out VolumeTarget target, out string error)
    {
        target = Master;
        error = "";
        var t = text?.Trim() ?? "";
        if (t.Equals("master", StringComparison.OrdinalIgnoreCase)) return true;
        if (t.StartsWith("app:", StringComparison.OrdinalIgnoreCase))
        {
            var exe = t[4..].Trim();
            if (exe.Length == 0 || exe.IndexOfAny(['\\', '/']) >= 0)
            {
                error = $"bad volume target '{text}'";
                return false;
            }
            if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe += ".exe";
            target = new VolumeTarget(exe);
            return true;
        }
        error = $"volume target must be 'master' or 'app:<process.exe>' (got '{text}')";
        return false;
    }

    public bool Matches(string exeName) => App is not null && string.Equals(App, exeName, StringComparison.OrdinalIgnoreCase);
}

/// <summary>New level and/or mute for a volume command (null = leave unchanged).</summary>
internal readonly record struct VolumeChange(double? Level, bool? Muted);

internal static class VolumeMath
{
    public const double DefaultStep = 0.05;

    /// <summary>
    /// set/up/down change the level (clamped 0..1) and unmute a muted target when the new level is
    /// above 0, like the Windows volume flyout; toggleMute flips the mute only.
    /// </summary>
    public static VolumeChange Apply(double level, bool muted, VolumeCommand command, double? value, double? step)
    {
        var s = step is > 0 and <= 1 ? step.Value : DefaultStep;
        double? newLevel = command switch
        {
            VolumeCommand.Set => value is { } v && !double.IsNaN(v) ? Math.Clamp(v, 0, 1) : throw new ArgumentException("volume set needs a value 0..1"),
            VolumeCommand.Up => Math.Clamp(Math.Round(level + s, 4), 0, 1),
            VolumeCommand.Down => Math.Clamp(Math.Round(level - s, 4), 0, 1),
            _ => null,
        };
        if (command == VolumeCommand.ToggleMute) return new VolumeChange(null, !muted);
        bool? newMuted = muted && newLevel > 0 && command != VolumeCommand.Down ? false : null;
        return new VolumeChange(newLevel, newMuted);
    }
}

/// <summary>Picks the output device for an audioOutput action.</summary>
internal static class AudioOutputSelector
{
    /// <summary>
    /// "next" cycles through the active outputs (sorted by name, then id, so the order is stable)
    /// starting after the current default; anything else picks the first output whose name contains
    /// the text, case-insensitive. Returns null with an error when nothing fits.
    /// </summary>
    public static AudioDevice? Select(IReadOnlyList<AudioDevice> outputs, string device, out string error)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        error = "";
        var sorted = outputs
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.Id, StringComparer.Ordinal)
            .ToList();
        if (sorted.Count == 0)
        {
            error = "no active output devices";
            return null;
        }
        var wanted = device?.Trim() ?? "";
        if (wanted.Equals("next", StringComparison.OrdinalIgnoreCase))
        {
            var current = sorted.FindIndex(d => d.IsDefault);
            return sorted[(current + 1) % sorted.Count]; // no default (-1) → first
        }
        if (wanted.Length == 0)
        {
            error = "audioOutput needs a device";
            return null;
        }
        var match = sorted.FirstOrDefault(d => d.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase));
        if (match is null) error = $"no output matching '{wanted}'";
        return match;
    }
}
