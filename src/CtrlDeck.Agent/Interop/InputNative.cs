using System.Runtime.InteropServices;

namespace CtrlDeck.Agent.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct MouseInput
{
    public int Dx;
    public int Dy;
    public uint MouseData;
    public uint DwFlags;
    public uint Time;
    public nint DwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
internal struct KeybdInput
{
    public ushort WVk;
    public ushort WScan;
    public uint DwFlags;
    public uint Time;
    public nint DwExtraInfo;
}

/// <summary>The INPUT union; MOUSEINPUT is the largest member so the size matches the native struct (40 bytes on x64).</summary>
[StructLayout(LayoutKind.Explicit)]
internal struct InputUnion
{
    [FieldOffset(0)] public MouseInput Mi;
    [FieldOffset(0)] public KeybdInput Ki;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeInput
{
    public const uint TypeKeyboard = 1;
    public uint Type;
    public InputUnion U;

    public static NativeInput Key(ushort vk, ushort scan, uint flags) => new()
    {
        Type = TypeKeyboard,
        U = new InputUnion { Ki = new KeybdInput { WVk = vk, WScan = scan, DwFlags = flags } },
    };
}

internal static partial class InputNative
{
    public const uint KeyEventFExtendedKey = 0x0001;
    public const uint KeyEventFKeyUp = 0x0002;
    public const uint KeyEventFUnicode = 0x0004;
    private const uint MapVkVkToVsc = 0;

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint SendInput(uint nInputs, [In] NativeInput[] pInputs, int cbSize);

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    private static partial uint MapVirtualKey(uint uCode, uint uMapType);

    public static ushort ScanCode(ushort vk) => (ushort)MapVirtualKey(vk, MapVkVkToVsc);

    /// <summary>Sends the inputs; returns how many were inserted (fewer = blocked, e.g. by UIPI).</summary>
    public static uint Send(NativeInput[] inputs) =>
        inputs.Length == 0 ? 0 : SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeInput>());
}
