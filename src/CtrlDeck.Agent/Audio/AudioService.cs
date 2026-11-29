using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CtrlDeck.Agent.Actions;
using CtrlDeck.Agent.Interop;
using CtrlDeck.Agent.Util;
using CtrlDeck.Protocol;

namespace CtrlDeck.Agent.Audio;

/// <summary>
/// Core Audio state (mic, master volume, sessions, devices) and audio actions.
/// A dedicated MTA thread owns the COM objects' lifecycle: OS callbacks only set flags and wake it,
/// it re-binds after default-device changes and re-reads state (plus a resync every 5 s).
/// Actions run on pool threads (also MTA) under the same lock.
///
/// Mic = default capture endpoint for the eConsole role (the "default device" in Windows sound
/// settings, used by most recording apps). Mute actions also apply to the eCommunications default
/// when it is a different device, so the mic is really silent in Teams/Discord-style apps too.
/// </summary>
internal sealed class AudioService : IAudioExecutor, IDisposable
{
    private static readonly TimeSpan Resync = TimeSpan.FromSeconds(5);
    private const int MaxSessionName = 40;

    private readonly Action<StatePatch> _publish;
    private readonly Lock _gate = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Dictionary<string, SessionEntry> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly TaskCompletionSource _firstRefresh = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly NotificationClient _notificationClient;
    private readonly EndpointCallback _endpointCallback;
    private readonly SessionNotification _sessionNotification;
    private Thread? _worker;
    private volatile bool _stopping;
    private volatile bool _rebind = true;
    private volatile bool _devicesDirty = true;

    private IMMDeviceEnumerator? _enumerator;
    private IAudioEndpointVolume? _render;
    private IAudioEndpointVolume? _capture;
    private IAudioEndpointVolume? _commsCapture;
    private IAudioSessionManager2? _sessionManager;
    private string? _renderId;
    private string? _captureId;
    private string? _captureName;
    private AudioDevicesState _devices = new([], []);
    private DateTime _lastErrorLog;

    private sealed record SessionEntry(IAudioSessionControl2 Control, ISimpleAudioVolume Volume, SessionEvents Events,
        string Id, string Exe, string Name, string? Icon);

    public AudioService(Action<StatePatch> publish)
    {
        _publish = publish;
        _notificationClient = new NotificationClient(this);
        _endpointCallback = new EndpointCallback(this);
        _sessionNotification = new SessionNotification(this);
    }

    /// <summary>Completes after the first state read (diagnose waits for it).</summary>
    public Task FirstRefresh => _firstRefresh.Task;

    public void Start()
    {
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "CtrlDeck audio" };
        _worker.SetApartmentState(ApartmentState.MTA);
        _worker.Start();
    }

    /// <summary>Re-bind everything (after resume from sleep, devices may have changed).</summary>
    public void Invalidate()
    {
        _rebind = true;
        _devicesDirty = true;
        _signal.Set();
    }

    private void Wake(bool devices = false)
    {
        if (devices) _devicesDirty = true;
        _signal.Set();
    }

    private void WorkerLoop()
    {
        while (!_stopping)
        {
            var periodic = false;
            try
            {
                lock (_gate)
                {
                    if (_enumerator is null)
                    {
                        _enumerator = CoreAudioNative.Create<IMMDeviceEnumerator>(CoreAudioNative.ClsidMMDeviceEnumerator);
                        _enumerator.RegisterEndpointNotificationCallback(_notificationClient);
                    }
                    if (_rebind)
                    {
                        _rebind = false;
                        _devicesDirty = true;
                        Bind();
                    }
                    Refresh();
                }
                _firstRefresh.TrySetResult();
            }
            catch (Exception ex)
            {
                if (DateTime.UtcNow - _lastErrorLog > TimeSpan.FromMinutes(1))
                {
                    _lastErrorLog = DateTime.UtcNow;
                    Log.Warn("audio refresh failed", ex);
                }
                _rebind = true; // device invalidated etc.: start over on the next pass
                _firstRefresh.TrySetResult();
            }
            periodic = !_signal.WaitOne(Resync);
            if (periodic) _devicesDirty = true;
        }
        lock (_gate) Unbind();
    }

    // ---- binding -------------------------------------------------------------------------

    private void Bind()
    {
        Unbind();
        var e = _enumerator!;

        var renderDevice = DefaultDevice(e, EDataFlow.Render, ERole.Console);
        if (renderDevice is not null)
        {
            renderDevice.GetId(out var id);
            _renderId = id;
            _render = CoreAudioNative.Activate<IAudioEndpointVolume>(renderDevice, CoreAudioNative.IidAudioEndpointVolume);
            _render.RegisterControlChangeNotify(_endpointCallback);
            _sessionManager = CoreAudioNative.Activate<IAudioSessionManager2>(renderDevice, CoreAudioNative.IidAudioSessionManager2);
            // RegisterSessionNotification only delivers events once the enumerator has been fetched
            _sessionManager.GetSessionEnumerator(out var first);
            Marshal.ReleaseComObject(first);
            _sessionManager.RegisterSessionNotification(_sessionNotification);
        }

        var captureDevice = DefaultDevice(e, EDataFlow.Capture, ERole.Console);
        if (captureDevice is not null)
        {
            captureDevice.GetId(out var id);
            _captureId = id;
            _captureName = CoreAudioNative.FriendlyName(captureDevice);
            _capture = CoreAudioNative.Activate<IAudioEndpointVolume>(captureDevice, CoreAudioNative.IidAudioEndpointVolume);
            _capture.RegisterControlChangeNotify(_endpointCallback);
        }

        var commsDevice = DefaultDevice(e, EDataFlow.Capture, ERole.Communications);
        if (commsDevice is not null)
        {
            commsDevice.GetId(out var id);
            if (!string.Equals(id, _captureId, StringComparison.Ordinal))
                _commsCapture = CoreAudioNative.Activate<IAudioEndpointVolume>(commsDevice, CoreAudioNative.IidAudioEndpointVolume);
        }
        Log.Info($"audio bound: output '{(_renderId is null ? "none" : DeviceName(_renderId))}', mic '{_captureName ?? "none"}'{(_commsCapture is null ? "" : " (+ separate communications mic)")}");
    }

    private string? DeviceName(string id)
    {
        try
        {
            _enumerator!.GetDevice(id, out var d);
            return CoreAudioNative.FriendlyName(d);
        }
        catch (COMException)
        {
            return null;
        }
    }

    private void Unbind()
    {
        TryCom(() => _render?.UnregisterControlChangeNotify(_endpointCallback));
        TryCom(() => _capture?.UnregisterControlChangeNotify(_endpointCallback));
        TryCom(() => _sessionManager?.UnregisterSessionNotification(_sessionNotification));
        foreach (var s in _sessions.Values) TryCom(() => s.Control.UnregisterAudioSessionNotification(s.Events));
        _sessions.Clear();
        _render = _capture = _commsCapture = null;
        _sessionManager = null;
        _renderId = _captureId = _captureName = null;
    }

    private static IMMDevice? DefaultDevice(IMMDeviceEnumerator e, EDataFlow flow, ERole role)
    {
        try
        {
            e.GetDefaultAudioEndpoint(flow, role, out var device);
            return device;
        }
        catch (COMException ex) when (ex.HResult == CoreAudioNative.ENotFound)
        {
            return null; // no device of that kind
        }
    }

    private static void TryCom(Action a)
    {
        try { a(); }
        catch (COMException) { }
        catch (InvalidComObjectException) { }
    }

    // ---- reading -------------------------------------------------------------------------

    private void Refresh()
    {
        MicState mic;
        if (_capture is null)
        {
            mic = new MicState(false, false);
        }
        else
        {
            _capture.GetMute(out var muted);
            mic = new MicState(true, muted, _captureName);
        }

        var master = new MasterVolume(0, false);
        if (_render is not null)
        {
            _render.GetMasterVolumeLevelScalar(out var level);
            _render.GetMute(out var muted);
            master = new MasterVolume(Math.Round(level, 3), muted);
        }

        if (_devicesDirty)
        {
            _devicesDirty = false;
            _devices = new AudioDevicesState(ListDevices(EDataFlow.Render, _renderId), ListDevices(EDataFlow.Capture, _captureId));
        }

        var sessions = ReadSessions()
            .Select(s => new AudioSession(s.Entry.Id, s.Entry.Exe, s.Entry.Name, s.Level, s.Muted, s.Entry.Icon))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

        _publish(new StatePatch { Mic = mic, Volume = new VolumeState(master, sessions), AudioDevices = _devices });
    }

    private List<AudioDevice> ListDevices(EDataFlow flow, string? defaultId)
    {
        var list = new List<AudioDevice>();
        _enumerator!.EnumAudioEndpoints(flow, DeviceState.Active, out var collection);
        try
        {
            collection.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                collection.Item(i, out var d);
                d.GetId(out var id);
                var name = CoreAudioNative.FriendlyName(d) ?? id;
                list.Add(new AudioDevice(id, name, string.Equals(id, defaultId, StringComparison.Ordinal)));
            }
        }
        finally
        {
            Marshal.ReleaseComObject(collection);
        }
        return list;
    }

    private List<(SessionEntry Entry, double Level, bool Muted)> ReadSessions()
    {
        var result = new List<(SessionEntry, double, bool)>();
        if (_sessionManager is null) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        _sessionManager.GetSessionEnumerator(out var sessions);
        try
        {
            sessions.GetCount(out var count);
            for (var i = 0; i < count; i++)
            {
                try
                {
                    sessions.GetSession(i, out var control);
                    var c2 = (IAudioSessionControl2)control;
                    c2.GetState(out var state);
                    if (state == AudioSessionState.Expired) continue;
                    if (c2.IsSystemSoundsSession() == 0) continue; // S_OK = system sounds
                    c2.GetSessionInstanceIdentifier(out var instanceId);
                    if (!_sessions.TryGetValue(instanceId, out var entry))
                    {
                        entry = CreateEntry(c2, instanceId);
                        if (entry is null) continue;
                        _sessions[instanceId] = entry;
                    }
                    seen.Add(instanceId);
                    entry.Volume.GetMasterVolume(out var level);
                    entry.Volume.GetMute(out var muted);
                    result.Add((entry, Math.Round(level, 3), muted));
                }
                catch (COMException)
                {
                    // session went away while enumerating
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(sessions);
        }
        foreach (var gone in _sessions.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            var s = _sessions[gone];
            TryCom(() => s.Control.UnregisterAudioSessionNotification(s.Events));
            _sessions.Remove(gone);
        }
        return result;
    }

    private SessionEntry? CreateEntry(IAudioSessionControl2 control, string instanceId)
    {
        control.GetProcessId(out var pid);
        var path = Win32.ProcessPath(pid);
        if (path is null) return null; // process gone or inaccessible
        var exe = Path.GetFileName(path);
        control.GetDisplayName(out var display);
        // players like mpv put the whole media title/URL into the display name: prefer the exe's description then
        var name = !string.IsNullOrWhiteSpace(display) && !display.StartsWith('@') && display.Length <= MaxSessionName
            ? display
            : FileDescription(path) ?? Path.GetFileNameWithoutExtension(exe);
        if (name.Length > MaxSessionName) name = name[..MaxSessionName];
        var events = new SessionEvents(this);
        control.RegisterAudioSessionNotification(events);
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(instanceId)))[..12];
        return new SessionEntry(control, (ISimpleAudioVolume)control, events, id, exe, name, Icon(path));
    }

    private static string? FileDescription(string path)
    {
        try
        {
            var d = FileVersionInfo.GetVersionInfo(path).FileDescription;
            return string.IsNullOrWhiteSpace(d) ? null : d.Trim();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private string? Icon(string path)
    {
        if (_icons.TryGetValue(path, out var cached)) return cached;
        string? url = null;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is not null)
            {
                using var bmp = new Bitmap(32, 32);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    using var src = icon.ToBitmap();
                    g.DrawImage(src, 0, 0, 32, 32);
                }
                url = ImageData.ToPngDataUrl(bmp);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or ExternalException)
        {
            url = null;
        }
        _icons[path] = url;
        return url;
    }

    // ---- actions -------------------------------------------------------------------------

    public ActionOutcome Mic(MicCommand command)
    {
        lock (_gate)
        {
            if (_capture is null) return ActionOutcome.Fail("no microphone");
            try
            {
                _capture.GetMute(out var muted);
                var target = command switch
                {
                    MicCommand.Mute => true,
                    MicCommand.Unmute => false,
                    _ => !muted,
                };
                var ctx = Guid.Empty;
                _capture.SetMute(target, ref ctx);
                if (_commsCapture is not null) TryCom(() => { var c = Guid.Empty; _commsCapture.SetMute(target, ref c); });
                Wake();
                return ActionOutcome.Success;
            }
            catch (COMException ex)
            {
                Invalidate();
                return ActionOutcome.Fail($"mic: {ActionDispatcher.Short(ex.Message)}");
            }
        }
    }

    public ActionOutcome Volume(VolumeTarget target, VolumeCommand command, double? value, double? step)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_gate)
        {
            try
            {
                if (target.IsMaster)
                {
                    if (_render is null) return ActionOutcome.Fail("no output device");
                    _render.GetMasterVolumeLevelScalar(out var level);
                    _render.GetMute(out var muted);
                    var change = VolumeMath.Apply(level, muted, command, value, step);
                    var ctx = Guid.Empty;
                    if (change.Level is { } l) _render.SetMasterVolumeLevelScalar((float)l, ref ctx);
                    if (change.Muted is { } m) _render.SetMute(m, ref ctx);
                }
                else
                {
                    var matches = ReadSessions().Where(s => target.Matches(s.Entry.Exe)).ToList();
                    if (matches.Count == 0) return ActionOutcome.Fail($"{target.App} has no audio session");
                    var change = VolumeMath.Apply(matches[0].Level, matches[0].Muted, command, value, step);
                    foreach (var s in matches)
                    {
                        var ctx = Guid.Empty;
                        if (change.Level is { } l) s.Entry.Volume.SetMasterVolume((float)l, ref ctx);
                        if (change.Muted is { } m) s.Entry.Volume.SetMute(m, ref ctx);
                    }
                }
                Wake();
                return ActionOutcome.Success;
            }
            catch (COMException ex)
            {
                Invalidate();
                return ActionOutcome.Fail($"volume: {ActionDispatcher.Short(ex.Message)}");
            }
        }
    }

    public ActionOutcome SetOutput(string device)
    {
        lock (_gate)
        {
            if (_enumerator is null) return ActionOutcome.Fail("audio not ready");
            try
            {
                var outputs = ListDevices(EDataFlow.Render, _renderId);
                var chosen = AudioOutputSelector.Select(outputs, device, out var error);
                if (chosen is null) return ActionOutcome.Fail(error);
                if (chosen.IsDefault && !device.Trim().Equals("next", StringComparison.OrdinalIgnoreCase))
                    return new ActionOutcome(true, chosen.Name);
                var policy = CoreAudioNative.Create<IPolicyConfig>(CoreAudioNative.ClsidPolicyConfigClient);
                try
                {
                    foreach (var role in new[] { ERole.Console, ERole.Multimedia, ERole.Communications })
                    {
                        var hr = policy.SetDefaultEndpoint(chosen.Id, role);
                        if (hr < 0) return ActionOutcome.Fail($"could not switch to {chosen.Name} (0x{hr:X8})");
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(policy);
                }
                Invalidate();
                return new ActionOutcome(true, chosen.Name);
            }
            catch (COMException ex)
            {
                Invalidate();
                return ActionOutcome.Fail($"output: {ActionDispatcher.Short(ex.Message)}");
            }
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _signal.Set();
        if (_worker is { IsAlive: true } w && !w.Join(TimeSpan.FromSeconds(2))) Log.Warn("audio thread did not stop");
        lock (_gate)
        {
            if (_enumerator is not null) TryCom(() => _enumerator.UnregisterEndpointNotificationCallback(_notificationClient));
            _enumerator = null;
        }
        _signal.Dispose();
    }

    // ---- COM callbacks: never block, never call back into Core Audio here --------------

    private sealed class NotificationClient(AudioService owner) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, uint newState) => owner.Invalidate();
        public void OnDeviceAdded(string deviceId) => owner.Invalidate();
        public void OnDeviceRemoved(string deviceId) => owner.Invalidate();
        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
        {
            if (role != ERole.Multimedia) owner.Invalidate(); // console + communications cover what we bind
        }
        public void OnPropertyValueChanged(string deviceId, PropertyKey key)
        {
            if (key.FormatId == PropertyKey.DeviceFriendlyName.FormatId && key.PropertyId == PropertyKey.DeviceFriendlyName.PropertyId)
                owner.Invalidate();
        }
    }

    private sealed class EndpointCallback(AudioService owner) : IAudioEndpointVolumeCallback
    {
        public void OnNotify(nint notifyData) => owner.Wake();
    }

    private sealed class SessionNotification(AudioService owner) : IAudioSessionNotification
    {
        public void OnSessionCreated(IAudioSessionControl newSession) => owner.Wake();
    }

    private sealed class SessionEvents(AudioService owner) : IAudioSessionEvents
    {
        public void OnDisplayNameChanged(string newDisplayName, nint eventContext) { }
        public void OnIconPathChanged(string newIconPath, nint eventContext) { }
        public void OnSimpleVolumeChanged(float newVolume, bool newMute, nint eventContext) => owner.Wake();
        public void OnChannelVolumeChanged(uint channelCount, nint newChannelVolumeArray, uint changedChannel, nint eventContext) { }
        public void OnGroupingParamChanged(nint newGroupingParam, nint eventContext) { }
        public void OnStateChanged(AudioSessionState newState) => owner.Wake();
        public void OnSessionDisconnected(int disconnectReason) => owner.Wake();
    }
}
