using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using VivoWave.Models;

namespace VivoWave.Services;

public sealed class TelemetryService : IDisposable
{
    public const int AlertConfirmationSeconds = 20;
    public const int FanAlertTemperature = 75;

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    private const uint IOCTL_BATTERY_QUERY_TAG = 0x00294040;
    private const uint IOCTL_BATTERY_QUERY_INFORMATION = 0x00294044;
    private const uint IOCTL_BATTERY_QUERY_STATUS = 0x0029404C;
    private const uint BATTERY_POWER_ON_LINE = 0x00000001;
    private const uint BATTERY_DISCHARGING = 0x00000002;
    private const uint BATTERY_CHARGING = 0x00000004;
    private const uint BATTERY_UNKNOWN_CAPACITY = 0xFFFFFFFF;
    private const uint BATTERY_UNKNOWN_VOLTAGE = 0xFFFFFFFF;
    private const int BATTERY_UNKNOWN_RATE = unchecked((int)0x80000000);

    private const int ProcessorInformationLevel = 11;
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private static readonly Guid GUID_DEVICE_BATTERY = new("72631E54-78A4-11D0-BCF7-00AA00B7B32A");

    private readonly AtkAcpiService _acpi;
    private readonly ConfigService _config;
    private readonly object _historyLock = new();
    private readonly object _sensorLock = new();
    private readonly List<TelemetrySnapshot> _history = new(200);
    private readonly List<AlertEntry> _alerts = new(100);

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private readonly SustainedAlert _heatAlert = new();
    private readonly SustainedAlert _fanAlert = new();
    private string? _alertSource;
    private int _alertThreshold;

    // Estado incremental Win32 para GetSystemTimes (sem alocação WMI)
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasPrevCpuTimes;

    // Cache de dados estáticos da bateria via IOCTL_BATTERY_QUERY_INFORMATION
    private uint _cachedBatteryTag;
    private DateTime _batteryStaticUpdatedUtc = DateTime.MinValue;
    private int? _cachedDesignMwh;
    private int? _cachedFullMwh;
    private int? _cachedCycles;

    // Query PDH persistente para temperatura ACPI sem WMI
    private IntPtr _pdhQuery = IntPtr.Zero;
    private IntPtr _pdhTempCounter = IntPtr.Zero;
    private string _pdhTempSource = string.Empty;
    private bool _pdhInitAttempted;

    public event Action<TelemetrySnapshot>? SnapshotUpdated;
    public event Action<AlertEntry>? AlertTriggered;

    public TelemetrySnapshot? Latest { get; private set; }
    public string LogDirectory { get; }
    public string TelemetryBackendSummary => "Win32 direto (GetSystemTimes, CallNtPowerInformation, IOCTL_BATTERY, PDH)";

    public TelemetryService(AtkAcpiService acpi, ConfigService config)
    {
        _acpi = acpi;
        _config = config;
        LogDirectory = Path.Combine(_config.ConfigDirectory, "logs");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESSOR_POWER_INFORMATION
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_DOUBLE
    {
        public uint CStatus;
        public int Reserved;
        public double DoubleValue;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [DllImport("powrprof.dll")]
    private static extern int CallNtPowerInformation(
        int InformationLevel,
        IntPtr InputBuffer,
        int InputBufferLength,
        IntPtr OutputBuffer,
        int OutputBufferLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        ref Guid ClassGuid,
        string? Enumerator,
        IntPtr hwndParent,
        uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr DeviceInfoSet,
        IntPtr DeviceInfoData,
        ref Guid InterfaceClassGuid,
        uint MemberIndex,
        ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr DeviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData,
        IntPtr DeviceInterfaceDetailData,
        uint DeviceInterfaceDetailDataSize,
        out uint RequiredSize,
        IntPtr DeviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        uint nInBufferSize,
        byte[] lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(IntPtr hCounter, uint dwFormat, out uint lpdwType, out PDH_FMT_COUNTERVALUE_DOUBLE pValue);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhExpandWildCardPathW(string? szDataSource, string szWildCardPath, IntPtr mszExpandedPathList, ref uint pcchPathListLength, uint dwFlags);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr hQuery);

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (_cts is null) return;
        _cts.Cancel();
        if (_loopTask is not null)
        {
            try { await _loopTask; } catch { }
        }
        _cts.Dispose();
        _cts = null;
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        SampleAndNotify();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(ct))
        {
            SampleAndNotify();
        }
    }

    private void SampleAndNotify()
    {
        try
        {
            var snap = CollectOnce();
            Latest = snap;

            lock (_historyLock)
            {
                _history.Add(snap);
                if (_history.Count > 180)
                    _history.RemoveAt(0);
            }

            CheckAlerts(snap);
            if (_config.Current.CsvLoggingEnabled)
                AppendCsv(snap);

            SnapshotUpdated?.Invoke(snap);
        }
        catch { }
    }

    public TelemetrySnapshot CollectOnce()
    {
        int? rpm = _acpi.GetCpuFanRpm();
        int? gpuRpm = _acpi.GetGpuFanRpm();
        int? fanMode = _acpi.GetFanMode();
        var (tempC, tempSrc) = ReadCpuTemp();
        var (cpuPct, cpuFreq) = ReadCpuPerfWin32();
        var bat = ReadBatteryWin32();

        return new TelemetrySnapshot
        {
            Timestamp = DateTime.Now,
            CpuTempC = tempC,
            CpuTempSource = tempSrc,
            CpuUsagePct = cpuPct,
            CpuFreqMhz = cpuFreq,
            CpuFanRpm = rpm,
            GpuFanRpm = gpuRpm,
            AcpiFanMode = fanMode,
            BatteryPct = bat.Pct,
            BatteryCharging = bat.Charging,
            BatteryDischarging = bat.Discharging,
            BatteryPowerOnline = bat.PowerOnline,
            BatteryRateW = bat.RateW,
            BatteryVoltageMv = bat.VoltageMv,
            BatteryDesignMwh = bat.DesignMwh,
            BatteryFullMwh = bat.FullMwh,
            BatteryHealthPct = bat.HealthPct,
            BatteryWearPct = bat.WearPct,
            BatteryCycles = bat.Cycles
        };
    }

    private (double? TempC, string Source) ReadCpuTemp()
    {
        var pdh = ReadCpuTempPdh();
        if (pdh.TempC is not null)
            return pdh;

        return ReadCpuTempWmiFallback();
    }

    private (double? TempC, string Source) ReadCpuTempPdh()
    {
        lock (_sensorLock)
        {
            try
            {
                if (!_pdhInitAttempted)
                {
                    _pdhInitAttempted = true;
                    string? counterPath = FindBestThermalPdhCounter();
                    if (!string.IsNullOrWhiteSpace(counterPath) && PdhOpenQueryW(null, IntPtr.Zero, out IntPtr q) == 0)
                    {
                        if (PdhAddEnglishCounterW(q, counterPath, IntPtr.Zero, out IntPtr c) == 0)
                        {
                            _pdhQuery = q;
                            _pdhTempCounter = c;
                            _pdhTempSource = ExtractZoneName(counterPath);
                        }
                        else
                        {
                            PdhCloseQuery(q);
                        }
                    }
                }

                if (_pdhQuery != IntPtr.Zero && _pdhTempCounter != IntPtr.Zero)
                {
                    if (PdhCollectQueryData(_pdhQuery) == 0 &&
                        PdhGetFormattedCounterValue(_pdhTempCounter, PDH_FMT_DOUBLE, out _, out var val) == 0 &&
                        val.CStatus == 0)
                    {
                        double tempC = val.DoubleValue / 10.0 - 273.15;
                        if (tempC is >= -20 and <= 150)
                            return (Math.Round(tempC, 1), _pdhTempSource);
                    }
                }
            }
            catch { }
        }
        return (null, string.Empty);
    }

    private static string? FindBestThermalPdhCounter()
    {
        const string pattern = @"\Thermal Zone Information(*)\High Precision Temperature";
        uint len = 0;
        PdhExpandWildCardPathW(null, pattern, IntPtr.Zero, ref len, 0);
        if (len < 2) return null;

        IntPtr buf = Marshal.AllocHGlobal((int)(len * 2));
        try
        {
            if (PdhExpandWildCardPathW(null, pattern, buf, ref len, 0) != 0)
                return null;

            var paths = new List<string>();
            int offset = 0;
            while (offset < (int)len)
            {
                string? s = Marshal.PtrToStringUni(IntPtr.Add(buf, offset * 2));
                if (string.IsNullOrEmpty(s)) break;
                paths.Add(s);
                offset += s.Length + 1;
            }

            if (paths.Count == 0) return null;
            string? preferred = paths.FirstOrDefault(p => p.Contains(@"\_TZ.THRM", StringComparison.OrdinalIgnoreCase));
            return preferred ?? paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).First();
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static string ExtractZoneName(string counterPath)
    {
        int start = counterPath.IndexOf('(');
        int end = counterPath.IndexOf(')');
        if (start >= 0 && end > start + 1)
            return counterPath.Substring(start + 1, end - start - 1);
        return counterPath;
    }

    private static (double? TempC, string Source) ReadCpuTempWmiFallback()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT Name, Temperature, HighPrecisionTemperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            using var zones = searcher.Get();
            (double? TempC, string Source) fallback = (null, string.Empty);
            foreach (ManagementObject obj in zones)
            {
                using (obj)
                {
                    string name = obj["Name"]?.ToString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    double temp = uint.TryParse(obj["HighPrecisionTemperature"]?.ToString(), out uint precise) ? precise / 10.0 - 273.15 : double.NaN;
                    if (!(temp is >= -20 and <= 150) && uint.TryParse(obj["Temperature"]?.ToString(), out uint kelvin))
                        temp = kelvin - 273.15;
                    if (!(temp is >= -20 and <= 150)) continue;

                    var reading = (Math.Round(temp, 1), name);
                    if (name.Equals(@"\_TZ.THRM", StringComparison.OrdinalIgnoreCase)) return reading;
                    if (fallback.TempC is null || StringComparer.OrdinalIgnoreCase.Compare(name, fallback.Source) < 0)
                        fallback = reading;
                }
            }
            return fallback;
        }
        catch { }
        return (null, string.Empty);
    }

    private (double? UsagePct, double? FreqMhz) ReadCpuPerfWin32()
    {
        double? usage = ReadCpuUsageWin32();
        double? freq = ReadCpuFreqWin32();
        return (usage, freq);
    }

    private double? ReadCpuUsageWin32()
    {
        lock (_sensorLock)
        {
            if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
                return null;

            ulong idle = ToUInt64(idleFt);
            ulong kernel = ToUInt64(kernelFt);
            ulong user = ToUInt64(userFt);

            if (!_hasPrevCpuTimes)
            {
                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;
                _hasPrevCpuTimes = true;
                Thread.Sleep(60);
                if (!GetSystemTimes(out idleFt, out kernelFt, out userFt))
                    return 0;
                idle = ToUInt64(idleFt);
                kernel = ToUInt64(kernelFt);
                user = ToUInt64(userFt);
            }

            ulong dIdle = idle >= _prevIdle ? idle - _prevIdle : 0;
            ulong dKernel = kernel >= _prevKernel ? kernel - _prevKernel : 0;
            ulong dUser = user >= _prevUser ? user - _prevUser : 0;

            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;

            ulong total = dKernel + dUser;
            if (total == 0) return 0;
            ulong busy = total >= dIdle ? total - dIdle : 0;
            return Math.Clamp(Math.Round(busy * 100.0 / total, 1), 0, 100);
        }
    }

    private static double? ReadCpuFreqWin32()
    {
        try
        {
            int count = Math.Max(1, Environment.ProcessorCount);
            int structSize = Marshal.SizeOf<PROCESSOR_POWER_INFORMATION>();
            int totalBytes = count * structSize;
            IntPtr buf = Marshal.AllocHGlobal(totalBytes);
            try
            {
                int status = CallNtPowerInformation(ProcessorInformationLevel, IntPtr.Zero, 0, buf, totalBytes);
                if (status != 0) return null;

                double sum = 0;
                int valid = 0;
                for (int i = 0; i < count; i++)
                {
                    var info = Marshal.PtrToStructure<PROCESSOR_POWER_INFORMATION>(IntPtr.Add(buf, i * structSize));
                    uint mhz = info.CurrentMhz > 0 ? info.CurrentMhz : info.MaxMhz;
                    if (mhz > 0)
                    {
                        sum += mhz;
                        valid++;
                    }
                }
                return valid > 0 ? Math.Round(sum / valid, 0) : null;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        catch
        {
            return null;
        }
    }

    private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    private sealed record BatteryReading(
        int? Pct, bool Charging, bool Discharging, bool PowerOnline, double RateW,
        int? VoltageMv, int? DesignMwh, int? FullMwh, double? HealthPct, double? WearPct, int? Cycles);

    private BatteryReading ReadBatteryWin32()
    {
        int? pct = null;
        bool charging = false, discharging = false, powerOnline = false;
        double rateW = 0;
        int? voltageMv = null, designMwh = _cachedDesignMwh, fullMwh = _cachedFullMwh, cycles = _cachedCycles;

        try
        {
            var ps = System.Windows.Forms.SystemInformation.PowerStatus;
            if (ps.BatteryLifePercent is >= 0 and <= 1.0f)
                pct = (int)Math.Round(ps.BatteryLifePercent * 100);
            powerOnline = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        }
        catch { }

        string? devicePath = FindFirstBatteryDevicePath();
        if (!string.IsNullOrWhiteSpace(devicePath))
        {
            IntPtr hBat = CreateFileW(devicePath, GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (hBat != new IntPtr(-1))
            {
                try
                {
                    byte[] tagIn = BitConverter.GetBytes((uint)0);
                    byte[] tagOut = new byte[4];
                    if (DeviceIoControl(hBat, IOCTL_BATTERY_QUERY_TAG, tagIn, 4, tagOut, 4, out _, IntPtr.Zero))
                    {
                        uint tag = BitConverter.ToUInt32(tagOut, 0);
                        if (tag != 0)
                        {
                            lock (_sensorLock)
                            {
                                bool refreshStatic = tag != _cachedBatteryTag
                                    || (DateTime.UtcNow - _batteryStaticUpdatedUtc).TotalMinutes >= 5
                                    || _cachedDesignMwh is null
                                    || _cachedFullMwh is null;

                                if (refreshStatic)
                                {
                                    byte[] qIn = new byte[12];
                                    BitConverter.GetBytes(tag).CopyTo(qIn, 0);
                                    BitConverter.GetBytes(0u).CopyTo(qIn, 4); // BatteryInformation
                                    BitConverter.GetBytes(0u).CopyTo(qIn, 8);
                                    byte[] qOut = new byte[36];
                                    if (DeviceIoControl(hBat, IOCTL_BATTERY_QUERY_INFORMATION, qIn, 12, qOut, 36, out uint retInfo, IntPtr.Zero) && retInfo >= 36)
                                    {
                                        uint rawDesign = BitConverter.ToUInt32(qOut, 12);
                                        uint rawFull = BitConverter.ToUInt32(qOut, 16);
                                        uint rawCycles = BitConverter.ToUInt32(qOut, 32);

                                        _cachedDesignMwh = rawDesign is > 0 and < BATTERY_UNKNOWN_CAPACITY ? (int)rawDesign : null;
                                        _cachedFullMwh = rawFull is > 0 and < BATTERY_UNKNOWN_CAPACITY ? (int)rawFull : null;
                                        _cachedCycles = rawCycles < BATTERY_UNKNOWN_CAPACITY ? (int)rawCycles : null;
                                        _cachedBatteryTag = tag;
                                        _batteryStaticUpdatedUtc = DateTime.UtcNow;
                                    }
                                }

                                designMwh = _cachedDesignMwh;
                                fullMwh = _cachedFullMwh;
                                cycles = _cachedCycles;
                            }

                            byte[] waitStatus = new byte[20];
                            BitConverter.GetBytes(tag).CopyTo(waitStatus, 0);
                            byte[] statusOut = new byte[16];
                            if (DeviceIoControl(hBat, IOCTL_BATTERY_QUERY_STATUS, waitStatus, 20, statusOut, 16, out uint retSt, IntPtr.Zero) && retSt >= 16)
                            {
                                uint powerState = BitConverter.ToUInt32(statusOut, 0);
                                uint capacity = BitConverter.ToUInt32(statusOut, 4);
                                uint voltage = BitConverter.ToUInt32(statusOut, 8);
                                int rawRate = BitConverter.ToInt32(statusOut, 12);

                                powerOnline = (powerState & BATTERY_POWER_ON_LINE) != 0;
                                discharging = (powerState & BATTERY_DISCHARGING) != 0;
                                charging = (powerState & BATTERY_CHARGING) != 0;

                                if (voltage != BATTERY_UNKNOWN_VOLTAGE && voltage > 0)
                                    voltageMv = (int)voltage;

                                if (rawRate != BATTERY_UNKNOWN_RATE)
                                    rateW = Math.Round(rawRate / 1000.0, 2);

                                if (capacity != BATTERY_UNKNOWN_CAPACITY && fullMwh is > 0)
                                    pct = Math.Clamp((int)Math.Round(capacity * 100.0 / fullMwh.Value), 0, 100);
                            }
                        }
                    }
                }
                finally
                {
                    CloseHandle(hBat);
                }
            }
        }

        double? healthPct = null, wearPct = null;
        if (designMwh is > 0 && fullMwh is > 0)
        {
            healthPct = Math.Round(fullMwh.Value * 100.0 / designMwh.Value, 1);
            wearPct = Math.Round(Math.Max(0, 100.0 - healthPct.Value), 1);
        }

        return new BatteryReading(pct, charging, discharging, powerOnline, rateW, voltageMv, designMwh, fullMwh, healthPct, wearPct, cycles);
    }

    private static string? FindFirstBatteryDevicePath()
    {
        Guid batGuid = GUID_DEVICE_BATTERY;
        IntPtr hDevInfo = SetupDiGetClassDevsW(ref batGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
            return null;

        try
        {
            var ifaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            if (!SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref batGuid, 0, ref ifaceData))
                return null;

            SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
            if (reqSize <= 4)
                return null;

            IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
            try
            {
                Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, detailBuf, reqSize, out _, IntPtr.Zero))
                    return null;

                return Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
            }
            finally
            {
                Marshal.FreeHGlobal(detailBuf);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(hDevInfo);
        }
    }

    private void CheckAlerts(TelemetrySnapshot snap)
    {
        var cfg = _config.Current;
        int limit = cfg.AlertOverheatTempC;
        if (snap.CpuTempC is not null && !string.Equals(_alertSource, snap.CpuTempSource, StringComparison.OrdinalIgnoreCase))
        {
            _alertSource = snap.CpuTempSource;
            _heatAlert.Reset();
            _fanAlert.Reset();
        }
        if (limit != _alertThreshold)
        {
            _alertThreshold = limit;
            _heatAlert.Reset();
        }

        double? temp = snap.CpuTempC;
        bool hot = _heatAlert.Observe(snap.Timestamp, temp >= limit, temp <= limit - 3);
        if (!cfg.AlertFanStallEnabled) _fanAlert.Reset();
        bool fanStopped = cfg.AlertFanStallEnabled && _fanAlert.Observe(snap.Timestamp,
            snap.CpuFanRpm == 0 && temp >= FanAlertTemperature, snap.CpuFanRpm > 0 || temp <= FanAlertTemperature - 3);

        if (fanStopped)
        {
            AddAlert("Ventoinha sem rotação", $"O sensor registrou 0 RPM por pelo menos {AlertConfirmationSeconds} s, com temperatura interna de {temp:F1} °C.");
        }
        else if (hot)
        {
            AddAlert("Temperatura interna alta", $"O sensor do notebook marcou {temp:F1} °C após pelo menos {AlertConfirmationSeconds} s em {limit} °C ou mais.");
        }
    }

    internal sealed class SustainedAlert
    {
        private DateTime? _since;
        private DateTime _lastSample;
        private bool _notified;

        public bool Observe(DateTime now, bool aboveLimit, bool recovered)
        {
            if (recovered) _notified = false;
            if (!aboveLimit || now <= _lastSample || (now - _lastSample).TotalSeconds > 6)
                _since = null;
            _lastSample = now;
            if (_notified || !aboveLimit) return false;

            _since ??= now;
            if ((now - _since.Value).TotalSeconds < AlertConfirmationSeconds) return false;
            _notified = true;
            return true;
        }

        public void Reset()
        {
            _since = null;
            _notified = false;
        }
    }

    private void AddAlert(string title, string message)
    {
        var entry = new AlertEntry { Timestamp = DateTime.Now, Title = title, Message = message };
        lock (_historyLock)
        {
            _alerts.Insert(0, entry);
            if (_alerts.Count > 100) _alerts.RemoveAt(_alerts.Count - 1);
        }
        AlertTriggered?.Invoke(entry);
    }

    private void AppendCsv(TelemetrySnapshot snap)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            var file = Path.Combine(LogDirectory, FormattableString.Invariant($"telemetry-{snap.Timestamp:yyyy-MM-dd}.csv"));
            bool writeHeader = !File.Exists(file);
            using var sw = new StreamWriter(file, append: true);
            if (writeHeader)
            {
                sw.WriteLine("Timestamp;CpuTempC;CpuUsagePct;CpuFreqMhz;CpuFanRpm;GpuFanRpm;AcpiFanMode;BatteryPct;BatteryRateW;PowerOnline");
            }
            sw.WriteLine(string.Create(System.Globalization.CultureInfo.GetCultureInfo("pt-BR"),
                $"{snap.Timestamp:O};{snap.CpuTempC:F1};{snap.CpuUsagePct:F0};{snap.CpuFreqMhz:F0};{snap.CpuFanRpm};{snap.GpuFanRpm};{snap.AcpiFanMode};{snap.BatteryPct};{snap.BatteryRateW:F2};{snap.BatteryPowerOnline}"));
        }
        catch { }
    }

    public List<TelemetrySnapshot> GetHistorySnapshot()
    {
        lock (_historyLock) return _history.ToList();
    }

    public List<AlertEntry> GetAlertsSnapshot()
    {
        lock (_historyLock) return _alerts.ToList();
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        lock (_sensorLock)
        {
            if (_pdhQuery != IntPtr.Zero)
            {
                try { PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = IntPtr.Zero;
                _pdhTempCounter = IntPtr.Zero;
            }
        }
    }
}
