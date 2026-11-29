using System.Text.Json.Serialization;

namespace CtrlDeck.Protocol;

/// <summary>The deck layout and behaviour (config/deck.json).</summary>
public sealed record DeckConfig
{
    public int Version { get; init; } = 1;
    public DeckSettings Settings { get; init; } = new();
    public required string DefaultPage { get; init; }
    public required IReadOnlyList<Page> Pages { get; init; }
    public IReadOnlyList<Profile> Profiles { get; init; } = [];
}

public sealed record DeckSettings
{
    public bool Haptics { get; init; } = true;
    public int IdleDimSeconds { get; init; } = 120;
    public double IdleBrightness { get; init; } = 0.25;
    public NightSettings? Night { get; init; }
    public bool PixelShift { get; init; } = true;
    public int HoldMs { get; init; } = 500;
    public int DoubleTapMs { get; init; } = 300;
}

public sealed record NightSettings(string From, string To, double Brightness);

public sealed record Profile(string Process, string Page);

public sealed record Page
{
    public const int Columns = 5;
    public const int Rows = 3;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Parent { get; init; }
    public IReadOnlyList<Key> Keys { get; init; } = [];
    public IReadOnlyList<Control>? Strip { get; init; }
}

public sealed record Key
{
    public required string Id { get; init; }
    public int Row { get; init; }
    public int Col { get; init; }
    public int? ColSpan { get; init; }
    public int? RowSpan { get; init; }
    public string? Label { get; init; }
    public string? Icon { get; init; }
    public string? Color { get; init; }
    public DeckAction? Action { get; init; }
    public DeckAction? Hold { get; init; }
    public DeckAction? DoubleTap { get; init; }
    public ToggleSpec? Toggle { get; init; }
    public string? Active { get; init; }
    public KeyWidget? Widget { get; init; }
}

public sealed record ToggleSpec(DeckAction On, DeckAction Off, string? State = null);

public enum KeyWidget { NowPlaying, Stats, Clock }

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SliderControl), "slider")]
[JsonDerivedType(typeof(NowPlayingControl), "nowPlaying")]
[JsonDerivedType(typeof(StatsControl), "stats")]
public abstract record Control(string Id);

public sealed record SliderControl(string Id, string Target, string? Label = null) : Control(Id);

public sealed record NowPlayingControl(string Id) : Control(Id);

public sealed record StatsControl(string Id) : Control(Id);
