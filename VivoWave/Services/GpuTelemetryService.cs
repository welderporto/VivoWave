using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VivoWave.Services;

public sealed record OverlayHardwareMetrics(
    bool HasDedicatedGpu,
    double? GpuTempC,
    int? GpuUsagePct,
    double? GpuPowerW,
    int? GpuClockMhz,
    double? VramUsedGb,
    double? CpuPowerW,
    int? RealCpuClockMhz,
    double RamUsedGb,
    double RamTotalGb,
    int RamUsagePct,
    int? DiskUsagePct,
    double? DiskThroughputMbS,
    double? NetDownKbS,
    double? NetUpKbS);

/// <summary>
/// Coleta telemetria complementar sob demanda para o Metrics Overlay (GPU/iGPU, VRAM, clock real, energia, RAM, disco e rede),
/// utilizando APIs Win32 nativas, contadores PDH, ACPI ASUS e NVML dinâmico sem drivers extras.
/// </summary>
public sealed class GpuTelemetryService : IDisposable
{
    private readonly AtkAcpiService _acpi;
    private readonly object _lock = new();

    private bool _nvmlTried;
    private bool _nvmlReady;
    private nint _nvmlLib;
    private nint _nvmlDevice;

    private delegate int NvmlInitDelegate();
    private delegate int NvmlShutdownDelegate();
    private delegate int NvmlGetHandleByIndexDelegate(uint index, out nint device);
    private delegate int NvmlGetTempDelegate(nint device, int sensorType, out uint temp);
    private delegate int NvmlGetUtilDelegate(nint device, out NvmlUtilization utilization);
    private delegate int NvmlGetPowerDelegate(nint device, out uint powerMw);
    private delegate int NvmlGetClockDelegate(nint device, int clockType, out uint clockMhz);

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    private NvmlShutdownDelegate? _nvmlShutdown;
    private NvmlGetTempDelegate? _nvmlGetTemp;
    private NvmlGetUtilDelegate? _nvmlGetUtil;
    private NvmlGetPowerDelegate? _nvmlGetPower;
    private NvmlGetClockDelegate? _nvmlGetClock;

    private bool _cpuPowerTried;
    private PerformanceCounter? _cpuPowerCounter;

    private bool _cpuClockTried;
    private PerformanceCounter? _cpuBaseFreqCounter;
    private PerformanceCounter? _cpuPerfPctCounter;

    private bool _gpuEngTried;
    private DateTime _gpuEngRefreshUtc = DateTime.MinValue;
    private readonly List<PerformanceCounter> _gpuEngCounters = new();

    private bool _vramTried;
    private DateTime _vramRefreshUtc = DateTime.MinValue;
    private readonly List<(PerformanceCounter Ded, PerformanceCounter Shared)> _vramCounters = new();

    private bool _diskTried;
    private PerformanceCounter? _diskPctCounter;
    private PerformanceCounter? _diskBytesCounter;

    private bool _netTried;
    private DateTime _netRefreshUtc = DateTime.MinValue;
    private readonly List<(PerformanceCounter Down, PerformanceCounter Up)> _netCounters = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    public GpuTelemetryService(AtkAcpiService acpi)
    {
        _acpi = acpi;
    }

    public OverlayHardwareMetrics Collect(
        bool needPower,
        bool needUsage,
        bool needClocks,
        bool needRam,
        bool needVram,
        bool needDisk,
        bool needNet)
    {
        double? acpiGpuTemp = _acpi.GetAcpiGpuTempC();
        double? gpuTemp = acpiGpuTemp;
        int? gpuUsage = null;
        double? gpuPower = null;
        int? gpuClock = null;

        EnsureNvml();
        bool hasDedicatedGpu = (_nvmlReady && _nvmlDevice != 0) || acpiGpuTemp is not null;

        if (_nvmlReady && _nvmlDevice != 0)
        {
            try
            {
                if (gpuTemp is null && _nvmlGetTemp is not null && _nvmlGetTemp(_nvmlDevice, 0, out uint t) == 0 && t is > 0 and < 130)
                    gpuTemp = t;

                if (needUsage && _nvmlGetUtil is not null && _nvmlGetUtil(_nvmlDevice, out var u) == 0)
                    gpuUsage = Math.Clamp((int)u.Gpu, 0, 100);

                if (needPower && _nvmlGetPower is not null && _nvmlGetPower(_nvmlDevice, out uint mw) == 0 && mw > 0)
                    gpuPower = Math.Round(mw / 1000.0, 1);

                if (needClocks && _nvmlGetClock is not null && _nvmlGetClock(_nvmlDevice, 0, out uint mhz) == 0 && mhz > 0)
                    gpuClock = (int)mhz;
            }
            catch { }
        }

        if (needUsage && gpuUsage is null)
            gpuUsage = ReadGpuEngineUsagePct();

        double? vramUsedGb = needVram ? ReadVramUsedGb() : null;
        double? cpuPower = needPower ? ReadCpuPowerW() : null;
        int? realCpuClock = needClocks ? ReadRealCpuClockMhz() : null;

        double ramUsedGb = 0, ramTotalGb = 0;
        int ramPct = 0;
        if (needRam)
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
            {
                ramTotalGb = Math.Round(mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0), 1);
                ramUsedGb = Math.Round((mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0), 1);
                ramPct = (int)Math.Clamp(mem.dwMemoryLoad, 0, 100);
            }
        }

        var (diskPct, diskMbS) = needDisk ? ReadDiskStats() : (null, null);
        var (netDownKb, netUpKb) = needNet ? ReadNetworkStats() : (null, null);

        return new OverlayHardwareMetrics(
            hasDedicatedGpu,
            gpuTemp,
            gpuUsage,
            gpuPower,
            gpuClock,
            vramUsedGb,
            cpuPower,
            realCpuClock,
            ramUsedGb,
            ramTotalGb,
            ramPct,
            diskPct,
            diskMbS,
            netDownKb,
            netUpKb);
    }

    private void EnsureNvml()
    {
        if (_nvmlTried) return;
        lock (_lock)
        {
            if (_nvmlTried) return;
            _nvmlTried = true;

            try
            {
                if (!NativeLibrary.TryLoad("nvml.dll", out _nvmlLib))
                    return;

                if (!NativeLibrary.TryGetExport(_nvmlLib, "nvmlInit_v2", out nint pInit) ||
                    !NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetHandleByIndex_v2", out nint pHandle))
                {
                    NativeLibrary.Free(_nvmlLib);
                    _nvmlLib = 0;
                    return;
                }

                var init = Marshal.GetDelegateForFunctionPointer<NvmlInitDelegate>(pInit);
                if (init() != 0)
                {
                    NativeLibrary.Free(_nvmlLib);
                    _nvmlLib = 0;
                    return;
                }

                var getHandle = Marshal.GetDelegateForFunctionPointer<NvmlGetHandleByIndexDelegate>(pHandle);
                if (getHandle(0, out _nvmlDevice) != 0)
                    return;

                if (NativeLibrary.TryGetExport(_nvmlLib, "nvmlShutdown", out nint pShut))
                    _nvmlShutdown = Marshal.GetDelegateForFunctionPointer<NvmlShutdownDelegate>(pShut);
                if (NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetTemperature", out nint pTemp))
                    _nvmlGetTemp = Marshal.GetDelegateForFunctionPointer<NvmlGetTempDelegate>(pTemp);
                if (NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetUtilizationRates", out nint pUtil))
                    _nvmlGetUtil = Marshal.GetDelegateForFunctionPointer<NvmlGetUtilDelegate>(pUtil);
                if (NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetPowerUsage", out nint pPow))
                    _nvmlGetPower = Marshal.GetDelegateForFunctionPointer<NvmlGetPowerDelegate>(pPow);
                if (NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetClockInfo", out nint pClk))
                    _nvmlGetClock = Marshal.GetDelegateForFunctionPointer<NvmlGetClockDelegate>(pClk);

                _nvmlReady = true;
            }
            catch
            {
                _nvmlReady = false;
            }
        }
    }

    private double? ReadCpuPowerW()
    {
        lock (_lock)
        {
            if (!_cpuPowerTried)
            {
                _cpuPowerTried = true;
                try
                {
                    if (PerformanceCounterCategory.Exists("Energy Meter"))
                    {
                        var cat = new PerformanceCounterCategory("Energy Meter");
                        string[] names = cat.GetInstanceNames();
                        string[] preferred = { "CPU", "RAPL_Package0_PKG", "Package", "_Total" };
                        string? chosen = preferred.FirstOrDefault(p => names.Contains(p, StringComparer.OrdinalIgnoreCase))
                                         ?? names.FirstOrDefault(n => n.Contains("PKG", StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrWhiteSpace(chosen))
                        {
                            var pc = new PerformanceCounter("Energy Meter", "Power", chosen, readOnly: true);
                            pc.NextValue();
                            _cpuPowerCounter = pc;
                        }
                    }
                }
                catch { }
            }

            if (_cpuPowerCounter is null) return null;
            try
            {
                float mw = _cpuPowerCounter.NextValue();
                return mw > 0 ? Math.Round(mw / 1000.0, 1) : null;
            }
            catch
            {
                return null;
            }
        }
    }

    private int? ReadRealCpuClockMhz()
    {
        lock (_lock)
        {
            if (!_cpuClockTried)
            {
                _cpuClockTried = true;
                try
                {
                    if (PerformanceCounterCategory.Exists("Processor Information"))
                    {
                        _cpuBaseFreqCounter = new PerformanceCounter("Processor Information", "Processor Frequency", "0,_Total", readOnly: true);
                        _cpuPerfPctCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "0,_Total", readOnly: true);
                        _cpuBaseFreqCounter.NextValue();
                        _cpuPerfPctCounter.NextValue();
                    }
                }
                catch
                {
                    _cpuBaseFreqCounter?.Dispose();
                    _cpuPerfPctCounter?.Dispose();
                    _cpuBaseFreqCounter = null;
                    _cpuPerfPctCounter = null;
                }
            }

            if (_cpuBaseFreqCounter is null || _cpuPerfPctCounter is null) return null;
            try
            {
                float baseMhz = _cpuBaseFreqCounter.NextValue();
                float perfPct = _cpuPerfPctCounter.NextValue();
                if (baseMhz > 100 && perfPct > 1)
                    return Math.Clamp((int)Math.Round(baseMhz * perfPct / 100.0), 400, 7000);
            }
            catch { }
            return null;
        }
    }

    private int? ReadGpuEngineUsagePct()
    {
        lock (_lock)
        {
            try
            {
                if (!_gpuEngTried || (DateTime.UtcNow - _gpuEngRefreshUtc).TotalSeconds > 20)
                {
                    _gpuEngTried = true;
                    _gpuEngRefreshUtc = DateTime.UtcNow;
                    foreach (var c in _gpuEngCounters) c.Dispose();
                    _gpuEngCounters.Clear();

                    if (PerformanceCounterCategory.Exists("GPU Engine"))
                    {
                        var cat = new PerformanceCounterCategory("GPU Engine");
                        var instances = cat.GetInstanceNames()
                            .Where(n => n.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                            .Take(24);
                        foreach (string inst in instances)
                        {
                            try
                            {
                                var pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, readOnly: true);
                                pc.NextValue();
                                _gpuEngCounters.Add(pc);
                            }
                            catch { }
                        }
                    }
                }

                if (_gpuEngCounters.Count == 0) return null;
                double total = 0;
                foreach (var c in _gpuEngCounters)
                {
                    try { total += c.NextValue(); } catch { }
                }
                return Math.Clamp((int)Math.Round(total), 0, 100);
            }
            catch
            {
                return null;
            }
        }
    }

    private double? ReadVramUsedGb()
    {
        lock (_lock)
        {
            try
            {
                if (!_vramTried || (DateTime.UtcNow - _vramRefreshUtc).TotalSeconds > 30)
                {
                    _vramTried = true;
                    _vramRefreshUtc = DateTime.UtcNow;
                    foreach (var (ded, sh) in _vramCounters)
                    {
                        ded.Dispose();
                        sh.Dispose();
                    }
                    _vramCounters.Clear();

                    if (PerformanceCounterCategory.Exists("GPU Adapter Memory"))
                    {
                        var cat = new PerformanceCounterCategory("GPU Adapter Memory");
                        foreach (string inst in cat.GetInstanceNames().Take(4))
                        {
                            try
                            {
                                var ded = new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", inst, readOnly: true);
                                var sh = new PerformanceCounter("GPU Adapter Memory", "Shared Usage", inst, readOnly: true);
                                ded.NextValue();
                                sh.NextValue();
                                _vramCounters.Add((ded, sh));
                            }
                            catch { }
                        }
                    }
                }

                if (_vramCounters.Count == 0) return null;
                double maxAdapterBytes = 0;
                foreach (var (ded, sh) in _vramCounters)
                {
                    try
                    {
                        double d = Math.Max(0, ded.NextValue());
                        double s = Math.Max(0, sh.NextValue());
                        double sum = d > 1024 * 1024 ? d + s * 0.25 : d + s;
                        if (sum > maxAdapterBytes) maxAdapterBytes = sum;
                    }
                    catch { }
                }
                return maxAdapterBytes > 0 ? Math.Round(maxAdapterBytes / (1024.0 * 1024.0 * 1024.0), 2) : null;
            }
            catch
            {
                return null;
            }
        }
    }

    private (int? UsagePct, double? ThroughputMbS) ReadDiskStats()
    {
        lock (_lock)
        {
            if (!_diskTried)
            {
                _diskTried = true;
                try
                {
                    if (PerformanceCounterCategory.Exists("PhysicalDisk"))
                    {
                        _diskPctCounter = new PerformanceCounter("PhysicalDisk", "% Disk Time", "_Total", readOnly: true);
                        _diskBytesCounter = new PerformanceCounter("PhysicalDisk", "Disk Bytes/sec", "_Total", readOnly: true);
                        _diskPctCounter.NextValue();
                        _diskBytesCounter.NextValue();
                    }
                }
                catch
                {
                    _diskPctCounter?.Dispose();
                    _diskBytesCounter?.Dispose();
                    _diskPctCounter = null;
                    _diskBytesCounter = null;
                }
            }

            if (_diskPctCounter is null || _diskBytesCounter is null) return (null, null);
            try
            {
                int pct = Math.Clamp((int)Math.Round(_diskPctCounter.NextValue()), 0, 100);
                double mbS = Math.Max(0, Math.Round(_diskBytesCounter.NextValue() / (1024.0 * 1024.0), 1));
                return (pct, mbS);
            }
            catch
            {
                return (null, null);
            }
        }
    }

    private (double? DownKbS, double? UpKbS) ReadNetworkStats()
    {
        lock (_lock)
        {
            try
            {
                if (!_netTried || (DateTime.UtcNow - _netRefreshUtc).TotalSeconds > 30)
                {
                    _netTried = true;
                    _netRefreshUtc = DateTime.UtcNow;
                    foreach (var (d, u) in _netCounters)
                    {
                        d.Dispose();
                        u.Dispose();
                    }
                    _netCounters.Clear();

                    if (PerformanceCounterCategory.Exists("Network Interface"))
                    {
                        var cat = new PerformanceCounterCategory("Network Interface");
                        foreach (string inst in cat.GetInstanceNames().Take(8))
                        {
                            if (inst.Contains("Loopback", StringComparison.OrdinalIgnoreCase)) continue;
                            try
                            {
                                var down = new PerformanceCounter("Network Interface", "Bytes Received/sec", inst, readOnly: true);
                                var up = new PerformanceCounter("Network Interface", "Bytes Sent/sec", inst, readOnly: true);
                                down.NextValue();
                                up.NextValue();
                                _netCounters.Add((down, up));
                            }
                            catch { }
                        }
                    }
                }

                if (_netCounters.Count == 0) return (null, null);
                double totalDown = 0;
                double totalUp = 0;
                foreach (var (d, u) in _netCounters)
                {
                    try
                    {
                        totalDown += Math.Max(0, d.NextValue());
                        totalUp += Math.Max(0, u.NextValue());
                    }
                    catch { }
                }
                return (Math.Round(totalDown / 1024.0, 0), Math.Round(totalUp / 1024.0, 0));
            }
            catch
            {
                return (null, null);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _cpuPowerCounter?.Dispose();
            _cpuPowerCounter = null;
            _cpuBaseFreqCounter?.Dispose();
            _cpuBaseFreqCounter = null;
            _cpuPerfPctCounter?.Dispose();
            _cpuPerfPctCounter = null;
            _diskPctCounter?.Dispose();
            _diskPctCounter = null;
            _diskBytesCounter?.Dispose();
            _diskBytesCounter = null;

            foreach (var c in _gpuEngCounters) c.Dispose();
            _gpuEngCounters.Clear();
            foreach (var (d, s) in _vramCounters)
            {
                d.Dispose();
                s.Dispose();
            }
            _vramCounters.Clear();
            foreach (var (d, u) in _netCounters)
            {
                d.Dispose();
                u.Dispose();
            }
            _netCounters.Clear();

            if (_nvmlReady && _nvmlShutdown is not null)
            {
                try { _nvmlShutdown(); } catch { }
            }
            if (_nvmlLib != 0)
            {
                try { NativeLibrary.Free(_nvmlLib); } catch { }
                _nvmlLib = 0;
            }
        }
    }
}
