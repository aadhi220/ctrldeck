using System.Runtime.InteropServices;
using System.Text;
using CtrlDeck.Agent.Interop;
using CtrlDeck.Agent.Util;
using CtrlDeck.Protocol;

namespace CtrlDeck.Agent.Stats;

/// <summary>
/// CPU via PDH "\Processor Information(_Total)\% Processor Utility" (what Task Manager shows),
/// RAM via GlobalMemoryStatusEx, GPU via NVML when an NVIDIA driver is present.
/// </summary>
internal sealed unsafe class StatsService : IDisposable
{
    private const double Gib = 1024d * 1024 * 1024;
    private nint _query;
    private nint _cpuCounter;
    private bool _nvmlReady;
    private nint _gpu;
    private string? _gpuName;

    public StatsService(bool gpu)
    {
        InitCpu();
        if (gpu) InitGpu();
    }

    private void InitCpu()
    {
        if (StatsNative.PdhOpenQuery(null, 0, out _query) != 0) { _query = 0; return; }
        if (StatsNative.PdhAddEnglishCounter(_query, @"\Processor Information(_Total)\% Processor Utility", 0, out _cpuCounter) != 0
            && StatsNative.PdhAddEnglishCounter(_query, @"\Processor(_Total)\% Processor Time", 0, out _cpuCounter) != 0)
        {
            Log.Warn("PDH CPU counter unavailable");
            _ = StatsNative.PdhCloseQuery(_query);
            _query = 0;
            return;
        }
        _ = StatsNative.PdhCollectQueryData(_query); // first sample; rates need two
    }

    private void InitGpu()
    {
        try
        {
            if (StatsNative.NvmlInit() != 0) return;
            _nvmlReady = true;
            if (StatsNative.NvmlDeviceGetHandleByIndex(0, out _gpu) != 0) { _gpu = 0; return; }
            var name = stackalloc byte[96];
            if (StatsNative.NvmlDeviceGetName(_gpu, name, 96) == 0)
            {
                var span = new ReadOnlySpan<byte>(name, 96);
                var end = span.IndexOf((byte)0);
                _gpuName = Encoding.UTF8.GetString(end >= 0 ? span[..end] : span);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _gpu = 0; // no NVIDIA driver: no gpu stats
        }
    }

    public StatsState Sample()
    {
        var cpu = 0d;
        if (_query != 0 && StatsNative.PdhCollectQueryData(_query) == 0
            && StatsNative.PdhGetFormattedCounterValue(_cpuCounter, StatsNative.PdhFmtDouble, out _, out var v) == 0)
            cpu = Math.Clamp(v.DoubleValue / 100d, 0, 1);

        var mem = new MemoryStatusEx { DwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        double used = 0, total = 0;
        if (Win32.GlobalMemoryStatusEx(ref mem))
        {
            total = mem.UllTotalPhys / Gib;
            used = (mem.UllTotalPhys - mem.UllAvailPhys) / Gib;
        }
        return new StatsState(Math.Round(cpu, 3), Math.Round(used, 1), Math.Round(total, 1), SampleGpu());
    }

    private GpuStats? SampleGpu()
    {
        if (_gpu == 0) return null;
        try
        {
            if (StatsNative.NvmlDeviceGetUtilizationRates(_gpu, out var util) != 0) return null;
            StatsNative.NvmlDeviceGetTemperature(_gpu, 0 /* NVML_TEMPERATURE_GPU */, out var temp);
            StatsNative.NvmlDeviceGetMemoryInfo(_gpu, out var memory);
            return new GpuStats(_gpuName ?? "GPU", util.Gpu / 100d, temp, Math.Round(memory.Used / Gib, 2), Math.Round(memory.Total / Gib, 2));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _gpu = 0;
            return null;
        }
    }

    public void Dispose()
    {
        if (_query != 0) _ = StatsNative.PdhCloseQuery(_query);
        _query = 0;
        if (_nvmlReady) _ = StatsNative.NvmlShutdown();
        _nvmlReady = false;
    }
}
