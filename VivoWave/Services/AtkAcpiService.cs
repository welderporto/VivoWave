using System.Runtime.InteropServices;
using Microsoft.Win32;
using VivoWave.Models;

namespace VivoWave.Services;

public enum ThermalPolicyEndpoint
{
    Unknown,
    None,
    VivoBook0x00110019,
    RogTuf0x00120075
}

public sealed class AtkAcpiService
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint IOCTL_ATKACPI = 0x0022240C;

    public const uint METHOD_DSTS = 0x53545344; // "DSTS"
    public const uint METHOD_DEVS = 0x53564544; // "DEVS"
    public const uint METHOD_INIT = 0x54494E49; // "INIT"

    // Endpoints padrão MyASUS / Vivobook / Zenbook / ExpertBook (ATKACPI)
    public const uint DEVID_VIVO_FAN_MODE = 0x00110019; // 0=Padrão, 1=Sussurro, 2=Desempenho
    public const uint DEVID_CPU_FAN_RPM = 0x00110013;   // (raw & 0xFFFF) * 100
    public const uint DEVID_BATTERY_LIMIT = 0x00120057; // 40..100
    public const uint DEVID_FN_LOCK = 0x00100023;       // 0 ou 1
    public const uint DEVID_MIC_MUTE_LED = 0x00040017;  // 0 ou 1

    // Endpoints opcionais presentes em outros notebooks ASUS (ROG, TUF Gaming, ProArt ou SKUs com 2 fans/LED)
    private const uint DEVID_GPU_FAN_RPM = 0x00110014;
    private const uint DEVID_MID_FAN_RPM = 0x00110031;
    private const uint DEVID_FAN_CURVE_CPU = 0x00110024;
    public const uint DEVID_KBD_BACKLIGHT = 0x00050021;
    private const uint DEVID_PANEL_OVERDRIVE = 0x00050019;
    private const uint DEVID_PANEL_OVERDRIVE_SUP = 0x00050020;
    private const uint DEVID_BOOT_SOUND = 0x00130022;
    private const uint DEVID_ROG_THERMAL_POLICY = 0x00120075; // 0=Balanced, 1=Turbo, 2=Silent
    private const uint DEVID_ACPI_PPT_APUA0 = 0x001200A0;
    private const uint DEVID_ACPI_TEMP_CPU = 0x00120094;
    private const uint DEVID_ACPI_TEMP_GPU = 0x00120097;
    private const uint DEVID_VRAM_MEM = 0x000600C4;
    private const uint DEVID_GPU_ECO_ROG = 0x00090020;
    private const uint DEVID_GPU_ECO_VIVO = 0x00090120;
    private const uint DEVID_GPU_MUX_ROG = 0x00090016;
    private const uint DEVID_GPU_MUX_VIVO = 0x00090026;

    private readonly object _ioLock = new();
    private readonly byte[] _dstsIn = new byte[12];
    private readonly byte[] _dstsOut = new byte[16];
    private readonly byte[] _devsIn = new byte[16];
    private readonly byte[] _devsOut = new byte[16];
    private ThermalPolicyEndpoint _thermalEndpoint = ThermalPolicyEndpoint.Unknown;
    private bool? _gpuFanSupported;
    private bool? _midFanSupported;
    private bool? _kbdBacklightSupported;
    private uint? _gpuEcoEndpoint;
    private bool _gpuEcoChecked;
    private uint? _gpuMuxEndpoint;
    private bool _gpuMuxChecked;
    private bool? _panelOverdriveSupported;
    private bool? _bootSoundSupported;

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

    public bool IsDriverConnected()
    {
        lock (_ioLock)
        {
            IntPtr h = CreateFileW(@"\\.\ATKACPI", GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == new IntPtr(-1))
                return false;
            CloseHandle(h);
            return true;
        }
    }

    public bool QueryDSTS(uint deviceId, out uint rawStatus, out int win32Error)
    {
        rawStatus = 0;
        win32Error = 0;

        lock (_ioLock)
        {
            IntPtr h = CreateFileW(@"\\.\ATKACPI", GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == new IntPtr(-1))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            try
            {
                BitConverter.TryWriteBytes(_dstsIn.AsSpan(0, 4), METHOD_DSTS);
                BitConverter.TryWriteBytes(_dstsIn.AsSpan(4, 4), (uint)4);
                BitConverter.TryWriteBytes(_dstsIn.AsSpan(8, 4), deviceId);

                if (!DeviceIoControl(h, IOCTL_ATKACPI, _dstsIn, (uint)_dstsIn.Length, _dstsOut, (uint)_dstsOut.Length, out _, IntPtr.Zero))
                {
                    win32Error = Marshal.GetLastWin32Error();
                    return false;
                }

                rawStatus = BitConverter.ToUInt32(_dstsOut, 0);
                return true;
            }
            finally
            {
                CloseHandle(h);
            }
        }
    }

    public bool WriteDEVS(uint deviceId, uint controlStatus, out int resultCode, out int win32Error)
    {
        resultCode = -1;
        win32Error = 0;

        lock (_ioLock)
        {
            IntPtr h = CreateFileW(@"\\.\ATKACPI", GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == new IntPtr(-1))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            try
            {
                BitConverter.TryWriteBytes(_devsIn.AsSpan(0, 4), METHOD_DEVS);
                BitConverter.TryWriteBytes(_devsIn.AsSpan(4, 4), (uint)8);
                BitConverter.TryWriteBytes(_devsIn.AsSpan(8, 4), deviceId);
                BitConverter.TryWriteBytes(_devsIn.AsSpan(12, 4), controlStatus);

                if (!DeviceIoControl(h, IOCTL_ATKACPI, _devsIn, (uint)_devsIn.Length, _devsOut, (uint)_devsOut.Length, out _, IntPtr.Zero))
                {
                    win32Error = Marshal.GetLastWin32Error();
                    return false;
                }

                resultCode = BitConverter.ToInt32(_devsOut, 0);
                return resultCode == 1;
            }
            finally
            {
                CloseHandle(h);
            }
        }
    }

    public int? GetCpuFanRpm()
    {
        if (!QueryDSTS(DEVID_CPU_FAN_RPM, out uint raw, out _))
            return null;
        if ((raw & 0x10000) == 0)
            return null;
        int val = (int)(raw & 0xFFFF);
        if (val > 120) // leitura inválida
            return null;
        return val * 100;
    }

    public bool SupportsGpuFan()
    {
        if (_gpuFanSupported is bool cached)
            return cached;
        bool supported = QueryDSTS(DEVID_GPU_FAN_RPM, out uint raw, out _) && (raw & 0x10000) != 0;
        _gpuFanSupported = supported;
        return supported;
    }

    public int? GetGpuFanRpm()
    {
        if (!SupportsGpuFan())
            return null;
        if (!QueryDSTS(DEVID_GPU_FAN_RPM, out uint raw, out _) || (raw & 0x10000) == 0)
            return null;
        int val = (int)(raw & 0xFFFF);
        if (val > 120)
            return null;
        return val * 100;
    }

    public bool SupportsKeyboardBacklight()
    {
        if (_kbdBacklightSupported is bool cached)
            return cached;
        bool supported = QueryDSTS(DEVID_KBD_BACKLIGHT, out uint raw, out _) && (raw & 0x10000) != 0;
        _kbdBacklightSupported = supported;
        return supported;
    }

    public bool SupportsMidFan()
    {
        if (_midFanSupported is bool cached)
            return cached;
        bool supported = QueryDSTS(DEVID_MID_FAN_RPM, out uint raw, out _) && (raw & 0x10000) != 0;
        _midFanSupported = supported;
        return supported;
    }

    public int? GetMidFanRpm()
    {
        if (!SupportsMidFan())
            return null;
        if (!QueryDSTS(DEVID_MID_FAN_RPM, out uint raw, out _) || (raw & 0x10000) == 0)
            return null;
        int val = (int)(raw & 0xFFFF);
        return val <= 120 ? val * 100 : null;
    }

    public double? GetAcpiCpuTempC()
    {
        if (!QueryDSTS(DEVID_ACPI_TEMP_CPU, out uint raw, out _) || (raw & 0x10000) == 0)
            return null;
        int val = (int)(raw & 0xFFFF);
        return val is > 0 and < 150 ? val : null;
    }

    public double? GetAcpiGpuTempC()
    {
        if (!QueryDSTS(DEVID_ACPI_TEMP_GPU, out uint raw, out _) || (raw & 0x10000) == 0)
            return null;
        int val = (int)(raw & 0xFFFF);
        return val is > 0 and < 150 ? val : null;
    }

    public bool SupportsGpuEco() => GetGpuEcoEndpoint() is not null;

    private uint? GetGpuEcoEndpoint()
    {
        if (_gpuEcoChecked) return _gpuEcoEndpoint;
        _gpuEcoChecked = true;
        if (QueryDSTS(DEVID_GPU_ECO_ROG, out uint rawRog, out _) && (rawRog & 0x10000) != 0)
            _gpuEcoEndpoint = DEVID_GPU_ECO_ROG;
        else if (QueryDSTS(DEVID_GPU_ECO_VIVO, out uint rawVivo, out _) && (rawVivo & 0x10000) != 0)
            _gpuEcoEndpoint = DEVID_GPU_ECO_VIVO;
        return _gpuEcoEndpoint;
    }

    public bool? GetGpuEcoEnabled()
    {
        if (GetGpuEcoEndpoint() is not uint ep) return null;
        if (!QueryDSTS(ep, out uint raw, out _) || (raw & 0x10000) == 0) return null;
        return (raw & 0xFFFF) == 1;
    }

    public (bool Success, string Message) SetGpuEco(bool eco)
    {
        if (GetGpuEcoEndpoint() is not uint ep)
            return (false, "Este modelo ASUS não possui controle de modo Eco da GPU via ACPI.");

        bool ok = WriteDEVS(ep, eco ? 1u : 0u, out int res, out int err);
        if (!ok)
            return (false, AppState.Instance.ShowTechnicalDetails
                ? $"Falha ao alternar GPU Eco (0x{ep:X8}, res={res}, win32={err})."
                : "Não foi possível alterar o modo da placa de vídeo dedicada.");

        return (true, eco
            ? "Modo Eco ativado: placa de vídeo dedicada desligada para economizar bateria."
            : "Modo Padrão ativado: placa de vídeo dedicada reativada (iGPU + dGPU).");
    }

    public bool SupportsGpuMux() => GetGpuMuxEndpoint() is not null;

    private uint? GetGpuMuxEndpoint()
    {
        if (_gpuMuxChecked) return _gpuMuxEndpoint;
        _gpuMuxChecked = true;
        if (QueryDSTS(DEVID_GPU_MUX_ROG, out uint rawRog, out _) && (rawRog & 0x10000) != 0)
            _gpuMuxEndpoint = DEVID_GPU_MUX_ROG;
        else if (QueryDSTS(DEVID_GPU_MUX_VIVO, out uint rawVivo, out _) && (rawVivo & 0x10000) != 0)
            _gpuMuxEndpoint = DEVID_GPU_MUX_VIVO;
        return _gpuMuxEndpoint;
    }

    public bool? GetGpuMuxUltimate()
    {
        if (GetGpuMuxEndpoint() is not uint ep) return null;
        if (!QueryDSTS(ep, out uint raw, out _) || (raw & 0x10000) == 0) return null;
        return (raw & 0xFFFF) == 0; // 0 = MUX direto (Ultimate), 1 = MSHybrid
    }

    public (bool Success, string Message) SetGpuMuxUltimate(bool ultimate)
    {
        if (GetGpuMuxEndpoint() is not uint ep)
            return (false, "Este notebook não possui chave MUX física via ATKACPI.");

        if (ultimate && GetGpuEcoEnabled() == true)
            SetGpuEco(false);

        bool ok = WriteDEVS(ep, ultimate ? 0u : 1u, out int res, out int err);
        if (!ok)
            return (false, AppState.Instance.ShowTechnicalDetails
                ? $"Falha ao configurar MUX Switch (0x{ep:X8}, res={res}, win32={err})."
                : "Não foi possível alterar o MUX Switch.");

        return (true, ultimate
            ? "Modo Ultimate (MUX direto) configurado. Reinicie o notebook para aplicar na GPU."
            : "Modo Híbrido (Standard) configurado no MUX. Reinicie o notebook para aplicar.");
    }

    public bool SupportsPanelOverdrive()
    {
        if (_panelOverdriveSupported is bool cached)
            return cached;
        bool supported = QueryDSTS(DEVID_PANEL_OVERDRIVE_SUP, out uint raw, out _) && (raw & 0x10000) != 0 && (raw & 0xFF) == 1;
        if (!supported)
            supported = QueryDSTS(DEVID_PANEL_OVERDRIVE, out uint raw2, out _) && (raw2 & 0x10000) != 0;
        _panelOverdriveSupported = supported;
        return supported;
    }

    public bool? GetPanelOverdrive()
    {
        if (!SupportsPanelOverdrive()) return null;
        if (!QueryDSTS(DEVID_PANEL_OVERDRIVE, out uint raw, out _) || (raw & 0x10000) == 0) return null;
        return (raw & 0xFF) == 1;
    }

    public (bool Success, string Message) SetPanelOverdrive(bool enabled)
    {
        if (!SupportsPanelOverdrive())
            return (false, "Este painel não expõe controle de Overdrive via ACPI.");
        bool ok = WriteDEVS(DEVID_PANEL_OVERDRIVE, enabled ? 1u : 0u, out int res, out int err);
        if (!ok)
            return (false, AppState.Instance.ShowTechnicalDetails
                ? $"Falha em Panel Overdrive (0x00050019, res={res}, win32={err})."
                : "Não foi possível alterar o Overdrive da tela.");
        return (true, $"Overdrive do painel {(enabled ? "ativado" : "desativado")}.");
    }

    public bool SupportsBootSound()
    {
        if (_bootSoundSupported is bool cached)
            return cached;
        bool supported = QueryDSTS(DEVID_BOOT_SOUND, out uint raw, out _) && (raw & 0x10000) != 0;
        _bootSoundSupported = supported;
        return supported;
    }

    public bool? GetBootSound()
    {
        if (!SupportsBootSound()) return null;
        if (!QueryDSTS(DEVID_BOOT_SOUND, out uint raw, out _) || (raw & 0x10000) == 0) return null;
        return (raw & 0xFF) == 1;
    }

    public (bool Success, string Message) SetBootSound(bool enabled)
    {
        if (!SupportsBootSound())
            return (false, "Este modelo não expõe controle do som de inicialização via ACPI.");
        bool ok = WriteDEVS(DEVID_BOOT_SOUND, enabled ? 1u : 0u, out int res, out int err);
        if (!ok)
            return (false, AppState.Instance.ShowTechnicalDetails
                ? $"Falha em Boot Sound (0x00130022, res={res}, win32={err})."
                : "Não foi possível alterar o som de inicialização.");
        return (true, $"Som de inicialização da ASUS {(enabled ? "ativado" : "desativado")}.");
    }

    public int? GetKeyboardBacklightLevel()
    {
        if (!SupportsKeyboardBacklight())
            return null;
        if (!QueryDSTS(DEVID_KBD_BACKLIGHT, out uint raw, out _) || (raw & 0x10000) == 0)
            return null;
        return (int)(raw & 0x3);
    }

    public (bool Success, string Message) SetKeyboardBacklightLevel(int level)
    {
        if (!SupportsKeyboardBacklight())
            return (false, "Este modelo ASUS não possui teclado retroiluminado controlável via ACPI.");

        int clamped = Math.Clamp(level, 0, 3);
        bool ok = WriteDEVS(DEVID_KBD_BACKLIGHT, 0x80u | (uint)clamped, out int res, out int err);
        string label = clamped switch
        {
            0 => "Desligado",
            1 => "Baixo",
            2 => "Médio",
            _ => "Alto"
        };
        if (!ok)
            return (false, AppState.Instance.ShowTechnicalDetails
                ? $"Falha ao ajustar teclado (0x00050021={clamped}, res={res}, win32={err})."
                : "Não foi possível alterar o brilho do teclado.");

        return (true, AppState.Instance.ShowTechnicalDetails
            ? $"Brilho do teclado (0x00050021) ajustado para {label} (nível {clamped})."
            : $"Brilho do teclado definido para: {label}.");
    }

    public ThermalPolicyEndpoint DetectThermalEndpoint()
    {
        if (_thermalEndpoint != ThermalPolicyEndpoint.Unknown)
            return _thermalEndpoint;

        if (QueryDSTS(DEVID_VIVO_FAN_MODE, out uint vivoRaw, out _) && (vivoRaw & 0x10000) != 0)
        {
            _thermalEndpoint = ThermalPolicyEndpoint.VivoBook0x00110019;
            return _thermalEndpoint;
        }

        if (QueryDSTS(DEVID_ROG_THERMAL_POLICY, out uint rogRaw, out _) && (rogRaw & 0x10000) != 0)
        {
            _thermalEndpoint = ThermalPolicyEndpoint.RogTuf0x00120075;
            return _thermalEndpoint;
        }

        _thermalEndpoint = ThermalPolicyEndpoint.None;
        return _thermalEndpoint;
    }

    public string DetectedThermalEndpointLabel => DetectThermalEndpoint() switch
    {
        ThermalPolicyEndpoint.VivoBook0x00110019 => "0x00110019 (MyASUS / Vivobook / Zenbook)",
        ThermalPolicyEndpoint.RogTuf0x00120075 => "0x00120075 (ROG / TUF / Pro)",
        _ => "Não detectado"
    };

    public int? GetFanMode()
    {
        var ep = DetectThermalEndpoint();
        if (ep == ThermalPolicyEndpoint.VivoBook0x00110019)
        {
            if (!QueryDSTS(DEVID_VIVO_FAN_MODE, out uint raw, out _) || (raw & 0x10000) == 0)
                return null;
            int mode = (int)(raw & 0xFF);
            return mode is >= 0 and <= 2 ? mode : null;
        }

        if (ep == ThermalPolicyEndpoint.RogTuf0x00120075)
        {
            if (!QueryDSTS(DEVID_ROG_THERMAL_POLICY, out uint raw, out _) || (raw & 0x10000) == 0)
                return null;
            int hwMode = (int)(raw & 0xFF);
            return hwMode switch
            {
                0 => 0, // Balanced -> Equilibrado
                2 => 1, // Silent -> Silencioso
                1 => 2, // Turbo -> Desempenho
                _ => null
            };
        }

        return null;
    }

    public (bool Success, string Message) SetFanMode(int mode)
    {
        if (mode is < 0 or > 2)
            return (false, "Modo de ventoinha não suportado neste modelo.");

        var ep = DetectThermalEndpoint();
        if (ep == ThermalPolicyEndpoint.None)
            return (false, "Este modelo ASUS não expõe troca de perfil de ventoinha via ATKACPI.");

        uint targetDevice = ep == ThermalPolicyEndpoint.RogTuf0x00120075
            ? DEVID_ROG_THERMAL_POLICY
            : DEVID_VIVO_FAN_MODE;

        uint payload = ep == ThermalPolicyEndpoint.RogTuf0x00120075
            ? mode switch { 1 => 2u, 2 => 1u, _ => 0u }
            : (uint)mode;

        bool ok = WriteDEVS(targetDevice, payload, out int res, out int err);
        if (!ok)
            return (false, AppState.Instance.ShowTechnicalDetails
                ? $"Falha ao gravar 0x{targetDevice:X8} (res={res}, win32={err})."
                : "Não foi possível alterar o modo da ventoinha no momento.");

        return (true, AppState.Instance.ShowTechnicalDetails
            ? $"Perfil ACPI 0x{targetDevice:X8} alterado para {FanModeName(mode)} ({payload})."
            : $"Modo da ventoinha alterado para {FanModeName(mode)}.");
    }

    public (bool Success, string Message) SetBatteryLimit(int pct, bool allowCustom, bool syncRegistryIfAdmin)
    {
        int clamped = Math.Clamp(pct, 40, 100);
        if (!allowCustom && clamped != 80 && clamped != 100)
            return (false, "Use 80% ou 100%, ou valide o limite personalizado (60%) antes de aplicar.");

        bool ok = WriteDEVS(DEVID_BATTERY_LIMIT, (uint)clamped, out int res, out int err);
        if (!ok)
            return (false, AppState.Instance.ShowTechnicalDetails
                ? $"Falha ao gravar limite de bateria 0x00120057={clamped}% (res={res}, win32={err})."
                : $"Não foi possível definir o limite da bateria para {clamped}%.");

        if (syncRegistryIfAdmin)
        {
            TrySyncChargingRateRegistry(clamped);
        }

        return (true, AppState.Instance.ShowTechnicalDetails
            ? $"Limite de carga ACPI (0x00120057) definido para {clamped}%."
            : $"Limite de carregamento da bateria definido para {clamped}%.");
    }

    private static void TrySyncChargingRateRegistry(int pct)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\ASUS\ASUS System Control Interface\AsusOptimization\ASUS Keyboard Hotkeys",
                writable: true);
            key?.SetValue("ChargingRate", pct, RegistryValueKind.DWord);
        }
        catch
        {
            // Ignora silenciosamente se não estiver em Admin
        }
    }

    public (bool Success, string Message) SetFnLock(bool enabled, bool inverted)
    {
        uint param = (enabled ^ inverted) ? 1u : 0u;
        bool ok = WriteDEVS(DEVID_FN_LOCK, param, out int res, out int err);
        if (!ok)
            return (false, AppState.Instance.ShowTechnicalDetails
                ? $"Falha em Fn-Lock 0x00100023 (res={res}, win32={err})."
                : "Não foi possível alterar a trava das teclas F1–F12.");

        return (true, AppState.Instance.ShowTechnicalDetails
            ? $"Fn-Lock ACPI (0x00100023) enviado com parâmetro {param} (estado lógico={(enabled ? "Ativado" : "Desativado")})."
            : $"Trava das teclas F1–F12 (Fn-Lock) {(enabled ? "ativada" : "desativada")}.");
    }

    public (bool Success, string Message) SetMicMuteLed(bool muted)
    {
        uint param = muted ? 1u : 0u;
        bool ok = WriteDEVS(DEVID_MIC_MUTE_LED, param, out int res, out int err);
        if (!ok)
            return (false, AppState.Instance.ShowTechnicalDetails
                ? $"Falha em MicMuteLed 0x00040017 (res={res}, win32={err})."
                : "Não foi possível alterar a luz do microfone.");

        return (true, AppState.Instance.ShowTechnicalDetails
            ? $"LED de microfone mudo (0x00040017) definido para {param}."
            : $"Luz do microfone mudo {(muted ? "acesa" : "apagada")}.");
    }

    public List<AcpiEndpointDiagnostic> RunReadOnlyDiagnostics()
    {
        var list = new List<(uint Id, string Name, string Category)>
        {
            (DEVID_VIVO_FAN_MODE, "MyASUS / VivoBook Fan Mode", "MyASUS (Vivobook / Zenbook / ExpertBook)"),
            (DEVID_CPU_FAN_RPM, "CPU Fan RPM", "MyASUS (Vivobook / Zenbook / ExpertBook)"),
            (DEVID_BATTERY_LIMIT, "Battery Health Charge Limit", "MyASUS / ASUS Padrão"),
            (DEVID_FN_LOCK, "Hardware Fn-Lock", "MyASUS / ASUS Padrão"),
            (DEVID_MIC_MUTE_LED, "Mic Mute LED", "MyASUS / ASUS Padrão"),
            (DEVID_KBD_BACKLIGHT, "Keyboard Backlight", "Opcional conforme modelo"),
            (DEVID_GPU_FAN_RPM, "GPU Fan RPM (2ª ventoinha)", "Opcional conforme modelo"),
            (DEVID_MID_FAN_RPM, "Mid Fan RPM (3ª ventoinha)", "Opcional conforme modelo"),
            (DEVID_FAN_CURVE_CPU, "Curva Manual ACPI CPU Fan", "Opcional conforme modelo"),
            (DEVID_PANEL_OVERDRIVE, "Overdrive do Painel (OD)", "Opcional conforme modelo"),
            (DEVID_BOOT_SOUND, "Som de Inicialização ASUS", "Opcional conforme modelo"),
            (DEVID_ROG_THERMAL_POLICY, "ROG/TUF Thermal Policy", "ROG / TUF / Pro"),
            (DEVID_ACPI_PPT_APUA0, "ACPI PPT / sPPT", "Opcional conforme modelo"),
            (DEVID_ACPI_TEMP_CPU, "ACPI Temp Sensor CPU ASUS", "Opcional conforme modelo"),
            (DEVID_ACPI_TEMP_GPU, "ACPI Temp Sensor GPU ASUS", "Opcional conforme modelo"),
            (DEVID_VRAM_MEM, "ACPI VRAM/UMA Allocation", "Opcional conforme modelo"),
            (DEVID_GPU_ECO_ROG, "GPU Eco Mode (ROG/TUF)", "Opcional conforme modelo"),
            (DEVID_GPU_ECO_VIVO, "GPU Eco Mode (Vivobook/Zenbook)", "Opcional conforme modelo"),
            (DEVID_GPU_MUX_ROG, "GPU MUX Switch (ROG/TUF)", "Opcional conforme modelo"),
            (DEVID_GPU_MUX_VIVO, "GPU MUX Switch (Vivobook/Pro)", "Opcional conforme modelo")
        };

        var results = new List<AcpiEndpointDiagnostic>(list.Count);
        foreach (var item in list)
        {
            bool ok = QueryDSTS(item.Id, out uint raw, out int err);
            bool present = ok && (raw & 0x10000) != 0;
            string interp = !ok
                ? $"WIN32_ERR={err} (não implementado)"
                : !present
                    ? $"0x{raw:X8} (Present=False)"
                    : item.Id switch
                    {
                        DEVID_CPU_FAN_RPM => $"Present=True, {(raw & 0xFFFF) * 100} RPM",
                        DEVID_GPU_FAN_RPM => $"Present=True, {(raw & 0xFFFF) * 100} RPM (2ª ventoinha)",
                        DEVID_KBD_BACKLIGHT => $"Present=True, Nível {(raw & 0x3)}",
                        DEVID_VIVO_FAN_MODE => $"Present=True, Modo={FanModeName((int)(raw & 0xFF))} (category=7, sem Full Speed)",
                        DEVID_BATTERY_LIMIT => $"Present=True, Battery Care v2",
                        _ => $"Present=True (Low=0x{(raw & 0xFFFF):X4})"
                    };

            results.Add(new AcpiEndpointDiagnostic
            {
                DeviceId = item.Id,
                Name = item.Name,
                Category = item.Category,
                Supported = present,
                RawStatus = raw,
                Win32Error = err,
                Interpretation = interp
            });
        }
        return results;
    }

    public static string FanModeName(int mode) => mode switch
    {
        0 => "Equilibrado",
        1 => "Silencioso",
        2 => "Desempenho",
        _ => $"Desconhecido ({mode})"
    };
}
