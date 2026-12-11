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
/// utilizando APIs Win32 nativas, query única PDH e NVML dinâmico, liberando todos os contadores quando o overlay é ocultado.
/// </summary>
public sealed class GpuTelemetryService : IDisposable
{
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);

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

    // Query única PDH compartilhada sob demanda (evita mapas globais de System.Diagnostics.PerformanceCounter)
    private nint _pdhQuery;
    private bool _pdhQueryOpenFailed;
    private bool _pdhHasFirstSample;
    private nint _pdhArrayBuf;
    private int _pdhArrayBufSize;

    private bool _cpuPowerTried;
    private nint _cCpuPower;
    private bool _cpuClockTried;
    private nint _cCpuBaseFreq;
    private nint _cCpuPerfPct;
    private bool _gpuEngTried;
    private nint _cGpuEng;
    private bool _vramTried;
    private nint _cVramDed;
    private nint _cVramShared;
    private bool _diskTried;
    private nint _cDiskPct;
    private nint _cDiskBytes;
    private bool _netTried;
    private nint _cNetRecv;
    private nint _cNetSent;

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

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_DOUBLE
    {
        public uint CStatus;
        public int Reserved;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM_DOUBLE
    {
        public nint szName;
        public PDH_FMT_COUNTERVALUE_DOUBLE FmtValue;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? szDataSource, nint dwUserData, out nint phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(nint hQuery, string szFullCounterPath, nint dwUserData, out nint phCounter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(nint hQuery);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(nint hCounter, uint dwFormat, out uint lpdwType, out PDH_FMT_COUNTERVALUE_DOUBLE pValue);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(nint hCounter, uint dwFormat, ref uint lpdwBufferSize, ref uint lpdwItemCount, nint itemBuffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(nint hQuery);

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

        double? vramUsedGb = null;
        double? cpuPower = null;
        int? realCpuClock = null;
        int? diskPct = null;
        double? diskMbS = null;
        double? netDownKb = null;
        double? netUpKb = null;

        bool needPdh = needPower || (needUsage && gpuUsage is null) || needClocks || needVram || needDisk || needNet;
        if (needPdh)
        {
            lock (_lock)
            {
                bool needsSecondSample = EnsurePdhCounters(needPower, needUsage && gpuUsage is null, needClocks, needVram, needDisk, needNet);
                if (_pdhQuery != 0 && PdhCollectQueryData(_pdhQuery) == 0)
                {
                    bool canRead = _pdhHasFirstSample && !needsSecondSample;
                    _pdhHasFirstSample = true;

                    if (canRead)
                    {
                        if (needUsage && gpuUsage is null)
                            gpuUsage = ReadGpuEngineUsagePdh();
                        if (needVram)
                            vramUsedGb = ReadVramUsedPdh();
                        if (needPower)
                            cpuPower = ReadCpuPowerPdh();
                        if (needClocks)
                            realCpuClock = ReadRealCpuClockPdh();
                        if (needDisk)
                            (diskPct, diskMbS) = ReadDiskStatsPdh();
                        if (needNet)
                            (netDownKb, netUpKb) = ReadNetworkStatsPdh();
                    }
                }
            }
        }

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

    private bool EnsurePdhCounters(bool power, bool gpu, bool clocks, bool vram, bool disk, bool net)
    {
        if (_pdhQueryOpenFailed)
            return false;

        if (_pdhQuery == 0)
        {
            if (PdhOpenQueryW(null, 0, out _pdhQuery) != 0 || _pdhQuery == 0)
            {
                _pdhQueryOpenFailed = true;
                return false;
            }
        }

        bool addedAny = false;
        if (power && !_cpuPowerTried)
        {
            _cpuPowerTried = true;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\Energy Meter(*)\Power", 0, out _cCpuPower) != 0)
                _cCpuPower = 0;
            else addedAny = true;
        }
        if (clocks && !_cpuClockTried)
        {
            _cpuClockTried = true;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\Processor Information(0,_Total)\Processor Frequency", 0, out _cCpuBaseFreq) != 0)
                _cCpuBaseFreq = 0;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\Processor Information(0,_Total)\% Processor Performance", 0, out _cCpuPerfPct) != 0)
                _cCpuPerfPct = 0;
            if (_cCpuBaseFreq != 0 || _cCpuPerfPct != 0) addedAny = true;
        }
        if (gpu && !_gpuEngTried)
        {
            _gpuEngTried = true;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\GPU Engine(*engtype_3D)\Utilization Percentage", 0, out _cGpuEng) != 0)
                _cGpuEng = 0;
            else addedAny = true;
        }
        if (vram && !_vramTried)
        {
            _vramTried = true;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", 0, out _cVramDed) != 0)
                _cVramDed = 0;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\GPU Adapter Memory(*)\Shared Usage", 0, out _cVramShared) != 0)
                _cVramShared = 0;
            if (_cVramDed != 0) addedAny = true;
        }
        if (disk && !_diskTried)
        {
            _diskTried = true;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\PhysicalDisk(_Total)\% Disk Time", 0, out _cDiskPct) != 0)
                _cDiskPct = 0;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\PhysicalDisk(_Total)\Disk Bytes/sec", 0, out _cDiskBytes) != 0)
                _cDiskBytes = 0;
            if (_cDiskPct != 0 || _cDiskBytes != 0) addedAny = true;
        }
        if (net && !_netTried)
        {
            _netTried = true;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\Network Interface(*)\Bytes Received/sec", 0, out _cNetRecv) != 0)
                _cNetRecv = 0;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\Network Interface(*)\Bytes Sent/sec", 0, out _cNetSent) != 0)
                _cNetSent = 0;
            if (_cNetRecv != 0 || _cNetSent != 0) addedAny = true;
        }

        return addedAny;
    }

    private static readonly int PdhItemStride = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>();

    private int ReadPdhArrayCount(nint counter)
    {
        if (counter == 0) return 0;
        uint sz = (uint)_pdhArrayBufSize;
        uint count = 0;
        int hr = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref sz, ref count, _pdhArrayBuf);
        if (hr == PDH_MORE_DATA || (sz > (uint)_pdhArrayBufSize && sz > 0))
        {
            int nextSize = (int)sz + 256;
            if (_pdhArrayBuf != 0)
                Marshal.FreeHGlobal(_pdhArrayBuf);
            _pdhArrayBuf = Marshal.AllocHGlobal(nextSize);
            _pdhArrayBufSize = nextSize;
            count = 0;
            hr = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref sz, ref count, _pdhArrayBuf);
        }
        return (hr == 0 && count > 0 && _pdhArrayBuf != 0) ? (int)count : 0;
    }

    private (string? Name, uint Status, double Value) ReadPdhArrayAt(int index)
    {
        nint itemPtr = IntPtr.Add(_pdhArrayBuf, index * PdhItemStride);
        nint szName = Marshal.ReadIntPtr(itemPtr);
        uint status = (uint)Marshal.ReadInt32(itemPtr, 8);
        double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(itemPtr, 16));
        string? name = szName != 0 ? Marshal.PtrToStringUni(szName) : null;
        return (name, status, value);
    }

    private static double? ReadSinglePdh(nint counter)
    {
        if (counter == 0) return null;
        if (PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE, out _, out var v) == 0 && v.CStatus == 0)
            return v.DoubleValue;
        return null;
    }

    private double? ReadCpuPowerPdh()
    {
        int count = ReadPdhArrayCount(_cCpuPower);
        if (count == 0) return null;

        double? pkgMatch = null;
        for (int i = 0; i < count; i++)
        {
            var (name, status, val) = ReadPdhArrayAt(i);
            if (status != 0 || string.IsNullOrWhiteSpace(name)) continue;

            if (name.Equals("CPU", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("RAPL_Package0_PKG", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Package", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("_Total", StringComparison.OrdinalIgnoreCase))
            {
                return val > 0 ? Math.Round(val / 1000.0, 1) : null;
            }
            if (pkgMatch is null && name.Contains("PKG", StringComparison.OrdinalIgnoreCase) && val > 0)
                pkgMatch = Math.Round(val / 1000.0, 1);
        }
        return pkgMatch;
    }

    private int? ReadRealCpuClockPdh()
    {
        if (ReadSinglePdh(_cCpuBaseFreq) is double baseMhz &&
            ReadSinglePdh(_cCpuPerfPct) is double perfPct &&
            baseMhz > 100 && perfPct > 1)
        {
            return Math.Clamp((int)Math.Round(baseMhz * perfPct / 100.0), 400, 7000);
        }
        return null;
    }

    private int? ReadGpuEngineUsagePdh()
    {
        int count = ReadPdhArrayCount(_cGpuEng);
        if (count == 0) return null;

        double total = 0;
        for (int i = 0; i < count; i++)
        {
            nint itemPtr = IntPtr.Add(_pdhArrayBuf, i * PdhItemStride);
            uint status = (uint)Marshal.ReadInt32(itemPtr, 8);
            if (status != 0) continue;
            double val = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(itemPtr, 16));
            if (val > 0)
                total += val;
        }
        return Math.Clamp((int)Math.Round(total), 0, 100);
    }

    private double? ReadVramUsedPdh()
    {
        int dedCount = ReadPdhArrayCount(_cVramDed);
        if (dedCount == 0) return null;

        double maxDed = 0;
        string? maxName = null;
        for (int i = 0; i < dedCount; i++)
        {
            var (name, status, val) = ReadPdhArrayAt(i);
            if (status != 0) continue;
            if (val >= maxDed)
            {
                maxDed = Math.Max(0, val);
                maxName = name;
            }
        }

        double sharedMatch = 0;
        if (!string.IsNullOrWhiteSpace(maxName) && _cVramShared != 0)
        {
            int shCount = ReadPdhArrayCount(_cVramShared);
            for (int i = 0; i < shCount; i++)
            {
                var (name, status, val) = ReadPdhArrayAt(i);
                if (status != 0) continue;
                if (string.Equals(name, maxName, StringComparison.OrdinalIgnoreCase))
                {
                    sharedMatch = Math.Max(0, val);
                    break;
                }
            }
        }

        double combined = maxDed > 1024 * 1024 ? maxDed + sharedMatch * 0.25 : maxDed + sharedMatch;
        return combined > 0 ? Math.Round(combined / (1024.0 * 1024.0 * 1024.0), 2) : null;
    }

    private (int? UsagePct, double? ThroughputMbS) ReadDiskStatsPdh()
    {
        int? pct = ReadSinglePdh(_cDiskPct) is double dPct ? Math.Clamp((int)Math.Round(dPct), 0, 100) : null;
        double? mbS = ReadSinglePdh(_cDiskBytes) is double dBytes ? Math.Max(0, Math.Round(dBytes / (1024.0 * 1024.0), 1)) : null;
        return (pct, mbS);
    }

    private (double? DownKbS, double? UpKbS) ReadNetworkStatsPdh()
    {
        double totalDown = 0;
        double totalUp = 0;
        bool hasAny = false;

        int recvCount = ReadPdhArrayCount(_cNetRecv);
        for (int i = 0; i < recvCount; i++)
        {
            var (name, status, val) = ReadPdhArrayAt(i);
            if (status != 0) continue;
            if (name is not null && name.Contains("Loopback", StringComparison.OrdinalIgnoreCase)) continue;
            totalDown += Math.Max(0, val);
            hasAny = true;
        }

        int sentCount = ReadPdhArrayCount(_cNetSent);
        for (int i = 0; i < sentCount; i++)
        {
            var (name, status, val) = ReadPdhArrayAt(i);
            if (status != 0) continue;
            if (name is not null && name.Contains("Loopback", StringComparison.OrdinalIgnoreCase)) continue;
            totalUp += Math.Max(0, val);
            hasAny = true;
        }

        return hasAny ? (Math.Round(totalDown / 1024.0, 0), Math.Round(totalUp / 1024.0, 0)) : (null, null);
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

    public void ReleaseTransientResources()
    {
        lock (_lock)
        {
            if (_pdhQuery != 0)
            {
                try { PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = 0;
            }
            if (_pdhArrayBuf != 0)
            {
                Marshal.FreeHGlobal(_pdhArrayBuf);
                _pdhArrayBuf = 0;
                _pdhArrayBufSize = 0;
            }
            _pdhQueryOpenFailed = false;
            _pdhHasFirstSample = false;
            _cpuPowerTried = false;
            _cCpuPower = 0;
            _cpuClockTried = false;
            _cCpuBaseFreq = 0;
            _cCpuPerfPct = 0;
            _gpuEngTried = false;
            _cGpuEng = 0;
            _vramTried = false;
            _cVramDed = 0;
            _cVramShared = 0;
            _diskTried = false;
            _cDiskPct = 0;
            _cDiskBytes = 0;
            _netTried = false;
            _cNetRecv = 0;
            _cNetSent = 0;
        }
    }

    public void Dispose()
    {
        ReleaseTransientResources();
        lock (_lock)
        {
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
