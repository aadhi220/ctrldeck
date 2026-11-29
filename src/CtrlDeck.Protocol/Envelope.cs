using System.Text.Json;

namespace CtrlDeck.Protocol;

/// <summary>Every WebSocket message: { v, type, id?, ts, payload }.</summary>
public sealed record Envelope(int V, string Type, string? Id, long Ts, JsonElement Payload)
{
    public const int CurrentVersion = 1;

    /// <summary>Wraps a typed payload for sending.</summary>
    public static string Serialize<T>(string type, T payload, string? id = null) =>
        JsonSerializer.Serialize(
            new OutgoingEnvelope<T>(CurrentVersion, type, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), payload),
            DeckJson.Options);

    /// <summary>Parses the envelope; the payload stays raw until the receiver knows its type.</summary>
    public static Envelope? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Envelope>(json, DeckJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads the payload as <typeparamref name="T"/>; null if it doesn't fit.</summary>
    public T? PayloadAs<T>() where T : class
    {
        try
        {
            return Payload.ValueKind == JsonValueKind.Undefined ? null : Payload.Deserialize<T>(DeckJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal sealed record OutgoingEnvelope<T>(int V, string Type, string? Id, long Ts, T Payload);

/// <summary>Message type names (the "type" field).</summary>
public static class MessageTypes
{
    public const string Hello = "hello";
    public const string Welcome = "welcome";
    public const string Error = "error";
    public const string Ping = "ping";
    public const string Pong = "pong";

    public const string ConfigPush = "config.push";
    public const string ConfigAccepted = "config.accepted";
    public const string StatePatch = "state.patch";
    public const string ActionInvoke = "action.invoke";
    public const string ActionResult = "action.result";

    public const string Snapshot = "snapshot";
    public const string View = "view";
    public const string KeyTrigger = "key.trigger";
    public const string ControlSet = "control.set";
    public const string PageSelect = "page.select";
    public const string KeyFeedback = "key.feedback";
}
