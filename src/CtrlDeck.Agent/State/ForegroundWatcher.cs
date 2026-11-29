using System.Runtime.InteropServices;
using CtrlDeck.Agent.Interop;
using CtrlDeck.Agent.Util;
using CtrlDeck.Protocol;

namespace CtrlDeck.Agent.State;

/// <summary>
/// Foreground app via SetWinEventHook(EVENT_SYSTEM_FOREGROUND) on its own thread with a message loop.
/// UWP apps hosted by ApplicationFrameHost.exe are resolved to the real app process.
/// </summary>
internal sealed unsafe class ForegroundWatcher : IDisposable
{
    private const int MaxTitle = 200;
    private static ForegroundWatcher? _instance;
    private readonly Action<StatePatch> _publish;
    private Thread? _thread;
    private uint _threadId;

    public ForegroundWatcher(Action<StatePatch> publish) => _publish = publish;

    public void Start()
    {
        _instance = this;
        _thread = new Thread(Loop) { IsBackground = true, Name = "CtrlDeck foreground" };
        _thread.Start();
    }

    /// <summary>Re-reads the foreground window (also used for title changes on the stats tick).</summary>
    public void Poll()
    {
        try
        {
            _publish(new StatePatch { Foreground = Read() });
        }
        catch (Exception ex)
        {
            Log.Warn("foreground read failed", ex);
        }
    }

    private void Loop()
    {
        _threadId = Win32.GetCurrentThreadId();
        var hook = Win32.SetWinEventHook(Win32.EventSystemForeground, Win32.EventSystemForeground, 0, &OnWinEvent, 0, 0,
            Win32.WinEventOutOfContext | Win32.WinEventSkipOwnProcess);
        if (hook == 0) Log.Warn("SetWinEventHook failed; foreground only updates every 2 s");
        Poll();
        while (Win32.GetMessage(out var msg, 0, 0, 0) > 0)
        {
            Win32.TranslateMessage(in msg);
            Win32.DispatchMessage(in msg);
        }
        if (hook != 0) Win32.UnhookWinEvent(hook);
    }

    [UnmanagedCallersOnly]
    private static void OnWinEvent(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            _instance?.Poll();
        }
        catch
        {
            // never let an exception cross the native boundary
        }
    }

    /// <summary>Process exe name and title of the foreground window.</summary>
    public static ForegroundState Read()
    {
        var hwnd = Win32.GetForegroundWindow();
        if (hwnd == 0) return new ForegroundState("");
        Win32.GetWindowThreadProcessId(hwnd, out var pid);
        var path = Win32.ProcessPath(pid);
        var exe = path is null ? "" : Path.GetFileName(path);
        if (exe.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            var real = HostedAppPid(hwnd, pid);
            if (real != 0 && Win32.ProcessPath(real) is { } realPath) exe = Path.GetFileName(realPath);
        }
        var title = Win32.WindowTitle(hwnd);
        if (title.Length > MaxTitle) title = title[..MaxTitle];
        return new ForegroundState(exe, title.Length == 0 ? null : title);
    }

    [ThreadStatic] private static uint _hostPid;
    [ThreadStatic] private static uint _foundPid;

    private static uint HostedAppPid(nint frame, uint hostPid)
    {
        _hostPid = hostPid;
        _foundPid = 0;
        Win32.EnumChildWindows(frame, &EnumChild, 0);
        return _foundPid;
    }

    [UnmanagedCallersOnly]
    private static int EnumChild(nint hwnd, nint lParam)
    {
        Win32.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid != 0 && pid != _hostPid)
        {
            _foundPid = pid;
            return 0; // stop
        }
        return 1;
    }

    public void Dispose()
    {
        if (_threadId != 0) Win32.PostThreadMessage(_threadId, Win32.WmQuit, 0, 0);
        _instance = null;
    }
}
