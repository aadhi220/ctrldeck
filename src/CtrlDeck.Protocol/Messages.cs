namespace CtrlDeck.Protocol;

// ---- handshake ----------------------------------------------------------------------

public enum ClientRole { Agent, Ui }

public sealed record ScreenSize(int Width, int Height);

/// <summary>First message on every socket. Agent fields or UI fields are set depending on role.</summary>
public sealed record HelloPayload(
    ClientRole Role,
    string? Token = null,
    string? AgentVersion = null,
    string? Machine = null,
    IReadOnlyList<string>? Capabilities = null,
    string? ClientVersion = null,
    ScreenSize? Screen = null);

public sealed record WelcomePayload(string HubVersion, int Protocol);

public static class ErrorCodes
{
    public const string BadToken = "badToken";
    public const string BadHello = "badHello";
    public const string UnsupportedVersion = "unsupportedVersion";
    public const string InvalidConfig = "invalidConfig";
    public const string Internal = "internal";
}

public sealed record ErrorPayload(string Code, string Message);

// ---- agent <-> hub ------------------------------------------------------------------

public sealed record ConfigPushPayload(DeckConfig Config, string Source);

public sealed record ConfigAcceptedPayload(string Hash);

public sealed record StatePatchPayload(StatePatch Patch);

public enum KeyTriggerKind { Tap, Hold, DoubleTap }

public sealed record ActionInvokePayload(string InvocationId, string KeyId, KeyTriggerKind Trigger, DeckAction Action);

public sealed record ActionResultPayload(string InvocationId, bool Ok, string? Message = null);

// ---- ui <-> hub ---------------------------------------------------------------------

public enum ViewReason { Default, Manual, Profile }

public sealed record View(string PageId, IReadOnlyList<string> FolderStack, ViewReason Reason);

public sealed record SnapshotPayload(DeckConfig? Config, DeckState State, View View);

public sealed record KeyTriggerPayload(string PageId, string KeyId, KeyTriggerKind Trigger);

public sealed record ControlSetPayload(string PageId, string ControlId, double Value, bool Final);

public sealed record PageSelectPayload(string PageId);

public sealed record KeyFeedbackPayload(string KeyId, bool Ok, string? Message = null);
