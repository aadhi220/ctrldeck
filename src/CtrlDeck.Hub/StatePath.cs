using System.Text.Json;
using CtrlDeck.Protocol;

namespace CtrlDeck.Hub;

/// <summary>Reads dotted camelCase paths like "mic.muted" from the deck state (same paths the UI uses).</summary>
public static class StatePath
{
    public static JsonElement? Read(DeckState state, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var el = JsonSerializer.SerializeToElement(state, DeckJson.Options);
        foreach (var part in path.Split('.'))
        {
            if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(part, out var child)) el = child;
            else if (el.ValueKind == JsonValueKind.Array && int.TryParse(part, out var i) && i >= 0 && i < el.GetArrayLength()) el = el[i];
            else return null;
        }

        return el;
    }

    /// <summary>True only for a JSON true at the path.</summary>
    public static bool ReadBool(DeckState state, string path) => Read(state, path) is { ValueKind: JsonValueKind.True };
}
