using System.Runtime.InteropServices;

namespace CtrlDeck.Agent.Stats;

[StructLayout(LayoutKind.Sequential)]
internal struct PdhFmtCounterValue
{
    public uint CStatus;
    public double DoubleValue; // union with long/pointer; 8-byte aligned at offset 8
}

[StructLayout(LayoutKind.Sequential)]
internal struct NvmlMemory
{
    public ulong Total;
    public ulong Free;
    public ulong Used;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NvmlUtilization
{
    public uint Gpu;
    public uint Memory;
}

internal static unsafe partial class StatsNative
{
    public const uint PdhFmtDouble = 0x00000200;

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint PdhOpenQuery(string? dataSource, nint userData, out nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint PdhAddEnglishCounter(nint query, string fullCounterPath, nint userData, out nint counter);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out PdhFmtCounterValue value);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCloseQuery(nint query);

    // NVML (nvml.dll ships with the NVIDIA driver in System32); any failure disables GPU stats
    [LibraryImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
    public static partial int NvmlInit();

    [LibraryImport("nvml.dll", EntryPoint = "nvmlShutdown")]
    public static partial int NvmlShutdown();

    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    public static partial int NvmlDeviceGetHandleByIndex(uint index, out nint device);

    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetName")]
    public static partial int NvmlDeviceGetName(nint device, byte* name, uint length);

    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates")]
    public static partial int NvmlDeviceGetUtilizationRates(nint device, out NvmlUtilization utilization);

    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")]
    public static partial int NvmlDeviceGetTemperature(nint device, int sensor, out uint temp);

    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo")]
    public static partial int NvmlDeviceGetMemoryInfo(nint device, out NvmlMemory memory);
}
