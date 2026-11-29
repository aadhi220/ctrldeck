using System.IO.Compression;
using CtrlDeck.Protocol;

namespace CtrlDeck.FakeAgent;

/// <summary>Plausible, changing PC state, and what actions do to it.</summary>
internal sealed class Simulation
{
    private static readonly (string Title, string Artist, string Album, double Hue)[] Tracks =
    [
        ("Midnight Drive", "Neon Coast", "Afterglow", 0.62),
        ("Paper Planes", "The Quiet Hours", "Fold", 0.08),
        ("Lighthouse", "Aria Vale", "Shorelines", 0.45),
        ("Static Bloom", "Kites & Wires", "Antenna", 0.85),
    ];

    private static readonly string[] Foregrounds = ["Code.exe", "chrome.exe"];

    private readonly Lock _lock = new();
    private readonly Random _rng = new(7);
    private bool _micMuted;
    private bool _playing = true;
    private int _track;
    private double _master = 0.42;
    private bool _masterMuted;
    private readonly Dictionary<string, double> _sessions = new() { ["Spotify.exe"] = 0.8, ["chrome.exe"] = 0.6, ["Discord.exe"] = 0.5 };
    private int _output;
    private int _foreground;
    private double _cpu = 0.15;
    private double _gpu = 0.05;

    public StatePatch Full()
    {
        lock (_lock)
        {
            return new StatePatch
            {
                Mic = Mic(),
                Media = Media(withArt: true),
                Volume = Volume(),
                AudioDevices = Devices(),
                Foreground = Foreground(),
                Stats = Stats(),
            };
        }
    }

    /// <summary>Every 2 s: stats; every 20 s the foreground app changes; volume drifts a little now and then.</summary>
    public StatePatch Tick(int n)
    {
        lock (_lock)
        {
            _cpu = Math.Clamp(_cpu + (_rng.NextDouble() - 0.5) * 0.2, 0.02, 0.98);
            _gpu = Math.Clamp(_gpu + (_rng.NextDouble() - 0.5) * 0.15, 0.0, 0.99);
            var patch = new StatePatch { Stats = Stats() };
            if (n % 10 == 0)
            {
                _foreground = (_foreground + 1) % Foregrounds.Length;
                patch = patch with { Foreground = Foreground() };
            }

            if (n % 7 == 0)
            {
                _sessions["chrome.exe"] = Math.Round(_rng.NextDouble(), 2);
                patch = patch with { Volume = Volume() };
            }

            return patch;
        }
    }

    /// <summary>State change caused by an action, or null if the action has no visible effect.</summary>
    public StatePatch? Apply(DeckAction action)
    {
        lock (_lock)
        {
            switch (action)
            {
                case MicAction m:
                    _micMuted = m.Command switch { MicCommand.Mute => true, MicCommand.Unmute => false, _ => !_micMuted };
                    return new StatePatch { Mic = Mic() };
                case MediaAction m:
                    switch (m.Command)
                    {
                        case MediaCommand.PlayPause: _playing = !_playing; return new StatePatch { Media = Media(withArt: false) };
                        case MediaCommand.Stop: _playing = false; return new StatePatch { Media = Media(withArt: false) };
                        case MediaCommand.Next: _track = (_track + 1) % Tracks.Length; break;
                        case MediaCommand.Previous: _track = (_track + Tracks.Length - 1) % Tracks.Length; break;
                    }

                    _playing = true;
                    return new StatePatch { Media = Media(withArt: true) };
                case VolumeAction v:
                    var current = v.Target == "master" ? _master : _sessions.GetValueOrDefault(v.Target["app:".Length..], 0.5);
                    var step = v.Step ?? 0.05;
                    var next = v.Command switch
                    {
                        VolumeCommand.Set => v.Value ?? current,
                        VolumeCommand.Up => current + step,
                        VolumeCommand.Down => current - step,
                        _ => current,
                    };
                    next = Math.Round(Math.Clamp(next, 0, 1), 3);
                    if (v.Target == "master")
                    {
                        _master = next;
                        if (v.Command == VolumeCommand.ToggleMute) _masterMuted = !_masterMuted;
                    }
                    else
                    {
                        _sessions[v.Target["app:".Length..]] = next;
                    }

                    return new StatePatch { Volume = Volume() };
                case AudioOutputAction:
                    _output = (_output + 1) % 2;
                    return new StatePatch { AudioDevices = Devices() };
                default:
                    return null;
            }
        }
    }

    private MicState Mic() => new(true, _micMuted, "Microphone Array (fake)");

    private MediaState Media(bool withArt)
    {
        var t = Tracks[_track];
        return new MediaState(true, _playing, "Spotify.exe", t.Title, t.Artist, t.Album, withArt ? Art(t.Hue) : null, CanNext: true, CanPrevious: true);
    }

    private VolumeState Volume() => new(new MasterVolume(_master, _masterMuted),
        [.. _sessions.Select(kv => new AudioSession("s-" + kv.Key, kv.Key, Path.GetFileNameWithoutExtension(kv.Key), kv.Value, false))]);

    private AudioDevicesState Devices() => new(
        [new AudioDevice("out-1", "Speakers (Realtek)", _output == 0), new AudioDevice("out-2", "Headphones (USB)", _output == 1)],
        [new AudioDevice("in-1", "Microphone Array (fake)", true)]);

    private ForegroundState Foreground()
    {
        var p = Foregrounds[_foreground];
        return new ForegroundState(p, p == "Code.exe" ? "ctrldeck - Visual Studio Code" : "New Tab - Google Chrome");
    }

    private StatsState Stats() => new(Math.Round(_cpu, 3), Math.Round(8 + _cpu * 4, 1), 15.7,
        new GpuStats("NVIDIA GeForce RTX 4060 Laptop GPU", Math.Round(_gpu, 3), Math.Round(40 + _gpu * 35), 0.6 + _gpu * 3, 8));

    // ---- tiny PNG generator: a diagonal two-tone gradient per track --------------------------

    private static string Art(double hue)
    {
        const int size = 96;
        var (r1, g1, b1) = Hsv(hue, 0.7, 0.95);
        var (r2, g2, b2) = Hsv((hue + 0.15) % 1, 0.8, 0.35);
        var raw = new byte[size * (size * 3 + 1)];
        for (var y = 0; y < size; y++)
        {
            var row = y * (size * 3 + 1);
            raw[row] = 0;   // filter: none
            for (var x = 0; x < size; x++)
            {
                var t = (x + y) / (2.0 * (size - 1));
                var ring = Math.Abs(Math.Sqrt(Math.Pow(x - size / 2.0, 2) + Math.Pow(y - size / 2.0, 2)) - size / 4.0) < 2 ? 0.25 : 0;
                var i = row + 1 + x * 3;
                raw[i] = (byte)Math.Clamp(r1 + (r2 - r1) * t + 255 * ring, 0, 255);
                raw[i + 1] = (byte)Math.Clamp(g1 + (g2 - g1) * t + 255 * ring, 0, 255);
                raw[i + 2] = (byte)Math.Clamp(b1 + (b2 - b1) * t + 255 * ring, 0, 255);
            }
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        WriteBe(ihdr, 0, size);
        WriteBe(ihdr, 4, size);
        ihdr[8] = 8;   // bit depth
        ihdr[9] = 2;   // truecolour RGB
        Chunk(png, "IHDR", ihdr);
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) zs.Write(raw);
            Chunk(png, "IDAT", z.ToArray());
        }

        Chunk(png, "IEND", []);
        return "data:image/png;base64," + Convert.ToBase64String(png.ToArray());
    }

    private static (double R, double G, double B) Hsv(double h, double s, double v)
    {
        var i = (int)(h * 6) % 6;
        var f = h * 6 - Math.Floor(h * 6);
        double p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
        var (r, g, b) = i switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
        return (r * 255, g * 255, b * 255);
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        WriteBe(len, 0, data.Length);
        s.Write(len);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = new byte[4];
        WriteBe(crc, 0, (int)Crc32([.. typeBytes, .. data]));
        s.Write(crc);
    }

    private static void WriteBe(byte[] b, int at, int v)
    {
        b[at] = (byte)(v >> 24);
        b[at + 1] = (byte)(v >> 16);
        b[at + 2] = (byte)(v >> 8);
        b[at + 3] = (byte)v;
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }

        return ~crc;
    }
}
