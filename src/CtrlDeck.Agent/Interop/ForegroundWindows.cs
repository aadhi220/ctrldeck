using System.Runtime.InteropServices;

namespace CtrlDeck.Agent.Interop;

/// <summary>
/// Brings a window the user just opened from the deck to the front. The agent is a background
/// process, so Windows' focus-stealing protection would otherwise leave new windows (Explorer
/// folders especially) behind the current app. The user pressed the key, so forcing it is right.
/// </summary>
internal static unsafe partial class ForegroundWindows
{
    private const int SwRestore = 9;
    private const uint GwOwner = 4;
    private const byte VkMenu = 0x12;
    private const uint KeyEventFKeyUp = 0x0002;

    /// <summary>Visible, unowned top-level windows with a title (what Alt+Tab would show).</summary>
    public static HashSet<nint> TopLevelWindows()
    {
        var set = new HashSet<nint>();
        var handle = GCHandle.Alloc(set);
        try
        {
            EnumWindows(&Collect, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return set;
    }

    /// <summary>
    /// Waits up to <paramref name="timeout"/> for a window that wasn't in <paramref name="before"/>
    /// (or, failing that, the main window of <paramref name="processId"/>) and brings it to the front.
    /// Returns false if no such window appeared.
    /// </summary>
    public static bool BringNewWindowToFront(HashSet<nint> before, int? processId, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(before);
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var target = FindNewWindow(before, processId);
            if (target != 0)
            {
                Thread.Sleep(80);   // let the window finish showing before activating it
                return Activate(target);
            }
            Thread.Sleep(100);
        }
        return false;
    }

    private static nint FindNewWindow(HashSet<nint> before, int? processId)
    {
        nint byProcess = 0;
        foreach (var h in TopLevelWindows())
        {
            if (before.Contains(h)) continue;
            if (processId is null) return h;
            GetWindowThreadProcessId(h, out var pid);
            if (pid == processId) return h;
            if (byProcess == 0) byProcess = h;   // e.g. a launcher stub handing off to another process
        }
        return byProcess;
    }

    /// <summary>Restores and activates <paramref name="hwnd"/>; true if it ended up in front.</summary>
    public static bool Activate(nint hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
        if (GetForegroundWindow() == hwnd) return true;

        // 1) share input state with the current foreground thread, which lifts the lock
        IsGUIThread(true);   // AttachThreadInput needs this thread to have a message queue
        var fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var me = GetCurrentThreadId();
        var attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(me, fgThread, false);
        }
        if (GetForegroundWindow() == hwnd) return true;

        // 2) fallback: a held Alt key also lifts the lock (Alt is released straight after)
        keybd_event(VkMenu, 0, 0, 0);
        SetForegroundWindow(hwnd);
        keybd_event(VkMenu, 0, KeyEventFKeyUp, 0);
        return GetForegroundWindow() == hwnd;
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint hwnd, nint lParam)
    {
        if (IsWindowVisible(hwnd) && GetWindow(hwnd, GwOwner) == 0 && GetWindowTextLengthW(hwnd) > 0)
            ((HashSet<nint>)GCHandle.FromIntPtr(lParam).Target!).Add(hwnd);
        return 1;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint hwnd, uint cmd);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int cmd);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsGUIThread([MarshalAs(UnmanagedType.Bool)] bool convert);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BringWindowToTop(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial void keybd_event(byte vk, byte scan, uint flags, nuint extraInfo);
}
