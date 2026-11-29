using CtrlDeck.Protocol;

namespace CtrlDeck.Hub;

/// <summary>All hub log lines (source-generated, no formatting cost when disabled).</summary>
internal static partial class Log
{
    // startup / config store
    [LoggerMessage(LogLevel.Warning, "{Problem}")]
    public static partial void SettingsProblem(this ILogger log, string problem);

    [LoggerMessage(LogLevel.Information, "CtrlDeck hub {Version} listening on {Listen}, data in {DataDir}, settings {Path}")]
    public static partial void Started(this ILogger log, string version, string listen, string dataDir, string path);

    [LoggerMessage(LogLevel.Information, "Serving UI from {Dir}")]
    public static partial void ServingUi(this ILogger log, string dir);

    [LoggerMessage(LogLevel.Warning, "No UI at {Dir} (index.html missing); only /healthz and /ws/* work")]
    public static partial void NoUi(this ILogger log, string dir);

    [LoggerMessage(LogLevel.Information, "No stored config at {Path}; waiting for the agent to push one")]
    public static partial void NoStoredConfig(this ILogger log, string path);

    [LoggerMessage(LogLevel.Warning, "Stored config {Path} is invalid, ignoring it: {Errors}")]
    public static partial void StoredConfigInvalid(this ILogger log, string path, IReadOnlyList<string> errors);

    [LoggerMessage(LogLevel.Information, "Loaded stored config {Path} ({Pages} pages, hash {Hash})")]
    public static partial void StoredConfigLoaded(this ILogger log, string path, int pages, string hash);

    [LoggerMessage(LogLevel.Warning, "Stored config {Path} could not be read: {Message}")]
    public static partial void StoredConfigUnreadable(this ILogger log, string path, string message);

    [LoggerMessage(LogLevel.Error, "Could not persist config to {Path}: {Message}")]
    public static partial void PersistFailed(this ILogger log, string path, string message);

    // connections
    [LoggerMessage(LogLevel.Warning, "Rejected {Role} connection: {Code} ({Message})")]
    public static partial void Rejected(this ILogger log, ClientRole role, string code, string message);

    [LoggerMessage(LogLevel.Error, "Error handling message from {Peer}")]
    public static partial void HandlerError(this ILogger log, Exception e, string peer);

    [LoggerMessage(LogLevel.Warning, "{Peer} silent for {Seconds:0}s, closing")]
    public static partial void PeerSilent(this ILogger log, string peer, double seconds);

    [LoggerMessage(LogLevel.Information, "New agent connection replaces the old one")]
    public static partial void AgentReplaced(this ILogger log);

    [LoggerMessage(LogLevel.Information, "Agent connected: machine {Machine}, version {Version}, capabilities [{Caps}]")]
    public static partial void AgentConnected(this ILogger log, string? machine, string? version, IReadOnlyList<string>? caps);

    [LoggerMessage(LogLevel.Information, "Agent disconnected")]
    public static partial void AgentDisconnected(this ILogger log);

    [LoggerMessage(LogLevel.Information, "UI connected (client {Version}, screen {Width}x{Height}); {Count} UI(s)")]
    public static partial void UiConnected(this ILogger log, string? version, int? width, int? height, int count);

    [LoggerMessage(LogLevel.Information, "UI disconnected; {Count} UI(s)")]
    public static partial void UiDisconnected(this ILogger log, int count);

    // config / navigation / keys
    [LoggerMessage(LogLevel.Warning, "config.push rejected: payload could not be parsed")]
    public static partial void ConfigUnparseable(this ILogger log);

    [LoggerMessage(LogLevel.Warning, "config.push from {Source} rejected, keeping the old config: {Errors}")]
    public static partial void ConfigRejected(this ILogger log, string source, IReadOnlyList<string> errors);

    [LoggerMessage(LogLevel.Information, "Config accepted from {Source}: {Pages} pages, hash {Hash}")]
    public static partial void ConfigAccepted(this ILogger log, string source, int pages, string hash);

    [LoggerMessage(LogLevel.Information, "Foreground {Process}: page '{Page}' ({Reason})")]
    public static partial void ForegroundView(this ILogger log, string process, string page, ViewReason reason);

    [LoggerMessage(LogLevel.Information, "page.select: unknown page '{Page}'")]
    public static partial void UnknownPage(this ILogger log, string page);

    [LoggerMessage(LogLevel.Information, "Key '{Key}' failed: {Message}")]
    public static partial void KeyFailed(this ILogger log, string key, string? message);

    [LoggerMessage(LogLevel.Information, "Key '{Key}': no result within {Seconds}s")]
    public static partial void KeyTimeout(this ILogger log, string key, double seconds);
}
