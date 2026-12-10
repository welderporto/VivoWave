using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace VivoWave.Services;

public enum SmuStatus : uint
{
    Unknown = 0,
    Ok = 0x01,
    CmdRejectedBusy = 0xFC,
    CmdRejectedPrereq = 0xFD,
    UnknownCmd = 0xFE,
    Failed = 0xFF
}

public sealed record SmuSafeLimits(
    int TctlTempC,
    int StapmW,
    int SlowPptW,
    int FastPptW,
    int ApuSkinTempC,
    string PowerBias);

public sealed record SmuApplyResult(
    bool Success,
    string Summary,
    IReadOnlyList<string> Details);

/// <summary>
/// Interface estritamente opt-in com o driver assinado WHQL PawnIO (HVCI-safe)
/// e o módulo RyzenSMU.bin para o socket FP6 (Cezanne/Barcelo — Ryzen 7 5825U).
/// Mantém travas rígidas de segurança no código e nunca instala ou carrega drivers sem ação explícita do usuário.
/// </summary>
public sealed class PawnIoOptionalService
{
    public const int MinTctlC = 75, MaxTctlOpenC = 95, MaxTctlLidClosedC = 82;
    public const int MinStapmW = 10, MaxStapmOpenW = 30, MaxStapmLidClosedW = 18;
    public const int MinSlowW = 10, MaxSlowOpenW = 32, MaxSlowLidClosedW = 20;
    public const int MinFastW = 12, MaxFastOpenW = 35, MaxFastLidClosedW = 22;
    public const int MinSkinC = 40, MaxSkinOpenC = 60, MaxSkinLidClosedC = 46;

    // Limites de referência padrão de fábrica (acima disso exige termo de ciência)
    public const int SafeRefTctlC = 88;
    public const int SafeRefStapmW = 25;
    public const int SafeRefSlowW = 28;
    public const int SafeRefFastW = 30;
    public const int SafeRefSkinC = 50;

    public static List<string> GetExceededSafeLimits(int tctlC, int stapmW, int slowW, int fastW, int skinC)
    {
        var list = new List<string>();
        if (tctlC > SafeRefTctlC) list.Add($"Limite de Temperatura ({tctlC} °C > {SafeRefTctlC} °C)");
        if (stapmW > SafeRefStapmW) list.Add($"Potência Contínua ({stapmW} W > {SafeRefStapmW} W)");
        if (slowW > SafeRefSlowW) list.Add($"Potência Média ({slowW} W > {SafeRefSlowW} W)");
        if (fastW > SafeRefFastW) list.Add($"Pico Curto ({fastW} W > {SafeRefFastW} W)");
        if (skinC > SafeRefSkinC) list.Add($"Temperatura da Carcaça ({skinC} °C > {SafeRefSkinC} °C)");
        return list;
    }

    public static List<string> GetExceededAdaptiveSafeLimits(int targetTempC, int maxPowerW)
    {
        var list = new List<string>();
        if (targetTempC > SafeRefTctlC) list.Add($"Temperatura Desejada ({targetTempC} °C > {SafeRefTctlC} °C)");
        if (maxPowerW > SafeRefStapmW) list.Add($"Máximo SMU Opcional ({maxPowerW} W > {SafeRefStapmW} W)");
        return list;
    }

    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    // Protocolo PawnIO (DeviceType = 0xA1B2)
    private const uint IOCTL_LOAD_BINARY = 0xA1B22084u;
    private const uint IOCTL_EXECUTE_FN = 0xA1B22104u;
    private const int FUNCTION_NAME_BYTES = 32;
    private const int POLL_LIMIT = 8192;

    // Socket FP6 (Cezanne/Barcelo — Family 25 Model 80 / Ryzen 7 5825U) MP1 Mailbox
    private const uint MP1_ADDR_MSG = 0x03B10528u;
    private const uint MP1_ADDR_RSP = 0x03B10564u;
    private const uint MP1_ADDR_ARG = 0x03B10998u;

    // Comandos MP1 seguros (nunca incluir VRM/PSI0 current, Curve Optimizer, PBO ou iGPU overclock)
    private const uint CMD_POWER_SAVING = 0x12u;
    private const uint CMD_MAX_PERFORMANCE = 0x11u;
    private const uint CMD_STAPM_LIMIT = 0x14u;
    private const uint CMD_FAST_LIMIT = 0x15u;
    private const uint CMD_SLOW_LIMIT = 0x16u;
    private const uint CMD_SLOW_TIME = 0x17u;
    private const uint CMD_STAPM_TIME = 0x18u;
    private const uint CMD_TCTL_TEMP = 0x19u;
    private const uint CMD_APU_SKIN_TEMP = 0x38u;

    private const string ISA_MUTEX_NAME = @"Global\Access_ISABUS.HTP.Method";
    private const string PCI_MUTEX_NAME = @"Global\Access_PCI";

    private readonly object _execLock = new();
    private readonly HashSet<uint> _rejectedPrereqCommands = new();

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[]? lpInBuffer,
        int nInBufferSize,
        byte[]? lpOutBuffer,
        int nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    public bool IsPawnIoInstalled()
    {
        if (CheckDeviceExists(@"\\?\GLOBALROOT\Device\PawnIO"))
            return true;
        return CheckDeviceExists(@"\\.\PawnIO");
    }

    private static bool CheckDeviceExists(string path)
    {
        try
        {
            using SafeFileHandle h = CreateFileW(path, GENERIC_READ,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (!h.IsInvalid)
                return true;
            // ERROR_ACCESS_DENIED (5) ainda indica que o device existe (requer Admin)
            return Marshal.GetLastWin32Error() == 5;
        }
        catch
        {
            return false;
        }
    }

    public string? GetInstalledVersion()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            return key?.GetValue("DisplayVersion")?.ToString();
        }
        catch
        {
            return null;
        }
    }

    public string? FindBundledPawnIoSetupExe()
    {
        var candidates = new List<string>();
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "PawnIO", "PawnIO_setup.exe"));

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
            candidates.Add(Path.Combine(localAppData, "VivoWave", "PawnIO", "PawnIO_setup.exe"));

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile))
            candidates.Add(Path.Combine(userProfile, "Downloads", "PawnIO_setup.exe"));

        foreach (string c in candidates)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(c) && File.Exists(c))
                    return c;
            }
            catch { }
        }
        return null;
    }

    public string? ResolveRyzenSmuBinPath(string? customPath)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(customPath))
            candidates.Add(customPath.Trim().Trim('"'));

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
            candidates.Add(Path.Combine(localAppData, "VivoWave", "PawnIO", "RyzenSMU.bin"));

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "PawnIO", "RyzenSMU.bin"));

        string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(progFiles))
        {
            candidates.Add(Path.Combine(progFiles, "PawnIO", "modules", "RyzenSMU.bin"));
            candidates.Add(Path.Combine(progFiles, "PawnIO", "RyzenSMU.bin"));
        }

        foreach (string c in candidates)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(c) && File.Exists(c))
                    return c;
            }
            catch { }
        }

        return null;
    }

    public (bool Ready, string Reason) IsReadyToExecute(bool userEnabled, string? customBinPath)
    {
        if (!AppState.Instance.Hardware.IsAmdCpu)
            return (false, "O controle avançado SMU (RyzenSMU) é exclusivo para processadores AMD Ryzen. Em notebooks ASUS com Intel, use o Modo Adaptativo e os perfis nativos de Desempenho.");
        if (!userEnabled)
            return (false, "Módulo opcional PawnIO desativado nas configurações.");
        if (!IsPawnIoInstalled())
            return (false, "Driver PawnIO não está instalado no sistema.");
        if (!AsusServicesManager.IsAdministrator())
            return (false, "Execução como Administrador é necessária para comunicação SMU via PawnIO.");
        if (ResolveRyzenSmuBinPath(customBinPath) is null)
            return (false, "Módulo assinado RyzenSMU.bin não encontrado. Selecione o caminho oficial nas opções.");
        return (true, "Pronto para execução SMU (Socket FP6 Barcelo / AMD Ryzen).");
    }

    public string GetStatusSummary(bool userEnabled, string? customBinPath = null)
    {
        if (!AppState.Instance.Hardware.IsAmdCpu)
            return "Indisponível em processadores Intel (exclusivo para AMD Ryzen). Use o Modo Adaptativo e os perfis nativos de Desempenho.";

        bool installed = IsPawnIoInstalled();
        if (!installed)
            return "Driver PawnIO não instalado. Clique em 'Instalar Driver PawnIO' abaixo para liberar o controle avançado de potência e temperatura (não recomendado se você usa anti-cheat FACEIT).";

        string? ver = GetInstalledVersion();
        string verSuffix = string.IsNullOrWhiteSpace(ver) ? "" : $" v{ver}";

        if (!userEnabled)
            return $"PawnIO{verSuffix} detectado no sistema, porém desativado por padrão nas opções do aplicativo.";

        string? binPath = ResolveRyzenSmuBinPath(customBinPath);
        if (binPath is null)
            return $"PawnIO{verSuffix} instalado e ativado, aguardando o módulo RyzenSMU.bin oficial.";

        if (!AsusServicesManager.IsAdministrator())
            return $"PawnIO{verSuffix} e RyzenSMU.bin prontos, mas requer execução como Administrador para comunicação SMU.";

        return $"PawnIO{verSuffix} ativo e pronto (módulo RyzenSMU carregável sob demanda — incompatível com FACEIT Anti-Cheat).";
    }

    public void ResetRejectedCommands()
    {
        lock (_execLock)
        {
            _rejectedPrereqCommands.Clear();
        }
    }

    public SmuApplyResult ApplySafeLimits(
        SmuSafeLimits limits,
        bool isAutoReapply,
        bool userEnabled,
        string? customBinPath)
    {
        var (ready, reason) = IsReadyToExecute(userEnabled, customBinPath);
        if (!ready)
            return new SmuApplyResult(false, reason, Array.Empty<string>());

        string? binPath = ResolveRyzenSmuBinPath(customBinPath);
        if (binPath is null)
            return new SmuApplyResult(false, "Módulo RyzenSMU.bin não encontrado.", Array.Empty<string>());

        // Travas conservadoras para plataforma AMD Ryzen mobile (Socket FP6 — 15 W / 1 ventoinha)
        int tctl = Math.Clamp(limits.TctlTempC, MinTctlC, MaxTctlOpenC);
        int stapmW = Math.Clamp(limits.StapmW, MinStapmW, MaxStapmOpenW);
        int slowW = Math.Clamp(Math.Max(limits.SlowPptW, stapmW), MinSlowW, MaxSlowOpenW);
        int fastW = Math.Clamp(Math.Max(limits.FastPptW, slowW), MinFastW, MaxFastOpenW);
        int skinC = Math.Clamp(limits.ApuSkinTempC, MinSkinC, MaxSkinOpenC);
        string powerBias = limits.PowerBias;

        bool lidClosed = AppState.Instance.ExternalMonitor.IsLidClosed;
        if (lidClosed)
        {
            tctl = Math.Min(tctl, MaxTctlLidClosedC);
            stapmW = Math.Min(stapmW, MaxStapmLidClosedW);
            slowW = Math.Min(slowW, MaxSlowLidClosedW);
            fastW = Math.Min(fastW, MaxFastLidClosedW);
            skinC = Math.Min(skinC, MaxSkinLidClosedC);
            if (string.Equals(powerBias, "MaxPerformance", StringComparison.OrdinalIgnoreCase))
                powerBias = "Auto";
        }

        if (!isAutoReapply)
            ResetRejectedCommands();

        var commands = new List<(string Name, uint Cmd, uint Arg)>
        {
            ("tctl-temp", CMD_TCTL_TEMP, (uint)tctl),
            ("stapm-limit", CMD_STAPM_LIMIT, (uint)(stapmW * 1000)),
            ("slow-limit", CMD_SLOW_LIMIT, (uint)(slowW * 1000)),
            ("fast-limit", CMD_FAST_LIMIT, (uint)(fastW * 1000)),
            ("stapm-time", CMD_STAPM_TIME, 64u),
            ("slow-time", CMD_SLOW_TIME, 128u),
            ("apu-skin-temp", CMD_APU_SKIN_TEMP, (uint)(skinC * 256))
        };

        if (string.Equals(powerBias, "PowerSaving", StringComparison.OrdinalIgnoreCase))
            commands.Add(("power-saving", CMD_POWER_SAVING, 0u));
        else if (string.Equals(powerBias, "MaxPerformance", StringComparison.OrdinalIgnoreCase))
            commands.Add(("max-performance", CMD_MAX_PERFORMANCE, 0u));

        lock (_execLock)
        {
            try
            {
                using SafeFileHandle? device = OpenAndLoadModule(binPath, out string openErr);
                if (device is null || device.IsInvalid)
                    return new SmuApplyResult(false, openErr, Array.Empty<string>());

                var details = new List<string>();
                int okCount = 0;

                using Mutex? isaMutex = TryOpenHardwareMutex(ISA_MUTEX_NAME);
                using Mutex? pciMutex = TryOpenHardwareMutex(PCI_MUTEX_NAME);
                bool isaLocked = TryAcquireMutex(isaMutex);
                bool pciLocked = TryAcquireMutex(pciMutex);
                try
                {
                    foreach (var (name, cmd, arg) in commands)
                    {
                        if (isAutoReapply && _rejectedPrereqCommands.Contains(cmd))
                        {
                            details.Add($"{name}: ignorado (recusado anteriormente com 0xFD)");
                            continue;
                        }

                        SmuStatus status = SendMp1Command(device, cmd, arg);
                        if (status == SmuStatus.Ok)
                        {
                            okCount++;
                            details.Add($"{name}=0x{arg:X}: OK");
                        }
                        else if (status == SmuStatus.CmdRejectedPrereq)
                        {
                            _rejectedPrereqCommands.Add(cmd);
                            details.Add($"{name}: CMD_REJECTED_PREREQ (ignorado em reaplicações automáticas)");
                        }
                        else
                        {
                            details.Add($"{name}: {status}");
                        }
                    }
                }
                finally
                {
                    SafeReleaseMutex(pciMutex, pciLocked);
                    SafeReleaseMutex(isaMutex, isaLocked);
                }

                string lidSuffix = lidClosed ? " (Proteção de tampa fechada aplicada)" : "";
                string summary = $"SMU FP6 aplicado ({okCount}/{commands.Count} comandos aceitos): Tctl={tctl}°C, STAPM={stapmW}W, Slow={slowW}W, Fast={fastW}W.{lidSuffix}";
                return new SmuApplyResult(okCount > 0, summary, details);
            }
            catch (Exception ex)
            {
                return new SmuApplyResult(false, $"Erro ao executar comandos SMU via PawnIO: {ex.Message}", Array.Empty<string>());
            }
        }
    }

    public (bool Success, string Message) ReadSmuInfoReadOnly(bool userEnabled, string? customBinPath)
    {
        var (ready, reason) = IsReadyToExecute(userEnabled, customBinPath);
        if (!ready)
            return (false, reason);

        string? binPath = ResolveRyzenSmuBinPath(customBinPath);
        if (binPath is null)
            return (false, "Módulo RyzenSMU.bin não encontrado.");

        lock (_execLock)
        {
            try
            {
                using SafeFileHandle? device = OpenAndLoadModule(binPath, out string openErr);
                if (device is null || device.IsInvalid)
                    return (false, openErr);

                ulong[] verOut = new ulong[1];
                bool verOk = ExecuteFunction(device, "ioctl_get_smu_version", Array.Empty<ulong>(), verOut);

                ulong[] codeOut = new ulong[1];
                bool codeOk = ExecuteFunction(device, "ioctl_get_code_name", Array.Empty<ulong>(), codeOut);

                string verStr = verOk ? $"0x{verOut[0]:X8}" : "indisponível";
                string codeStr = codeOk ? $"{codeOut[0]}" : "indisponível";
                return (verOk || codeOk, $"Leitura SMU Read-Only OK — SMU Version: {verStr} | CodeName ID: {codeStr}");
            }
            catch (Exception ex)
            {
                return (false, $"Falha na leitura SMU: {ex.Message}");
            }
        }
    }

    private static SafeFileHandle? OpenAndLoadModule(string binPath, out string error)
    {
        error = string.Empty;
        SafeFileHandle h = CreateFileW(@"\\?\GLOBALROOT\Device\PawnIO", GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            h.Dispose();
            h = CreateFileW(@"\\.\PawnIO", GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        }

        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            h.Dispose();
            error = $"Não foi possível abrir o dispositivo PawnIO (Win32={err}). Verifique privilégios de Administrador.";
            return null;
        }

        byte[] moduleBytes = File.ReadAllBytes(binPath);
        if (!DeviceIoControl(h, IOCTL_LOAD_BINARY, moduleBytes, moduleBytes.Length, null, 0, out _, IntPtr.Zero))
        {
            int err = Marshal.GetLastWin32Error();
            h.Dispose();
            error = $"IOCTL_LOAD_BINARY falhou ao carregar '{Path.GetFileName(binPath)}' (Win32={err}).";
            return null;
        }

        return h;
    }

    private static bool ExecuteFunction(SafeFileHandle device, string fnName, ulong[] inArgs, ulong[] outArgs)
    {
        byte[] req = new byte[FUNCTION_NAME_BYTES + (inArgs.Length * 8)];
        byte[] nameBytes = Encoding.ASCII.GetBytes(fnName);
        int nameCopy = Math.Min(nameBytes.Length, FUNCTION_NAME_BYTES - 1);
        Buffer.BlockCopy(nameBytes, 0, req, 0, nameCopy);
        if (inArgs.Length > 0)
            Buffer.BlockCopy(inArgs, 0, req, FUNCTION_NAME_BYTES, inArgs.Length * 8);

        byte[]? outBuf = outArgs.Length > 0 ? new byte[outArgs.Length * 8] : null;
        bool ok = DeviceIoControl(
            device,
            IOCTL_EXECUTE_FN,
            req,
            req.Length,
            outBuf,
            outBuf?.Length ?? 0,
            out _,
            IntPtr.Zero);

        if (ok && outBuf is not null && outArgs.Length > 0)
            Buffer.BlockCopy(outBuf, 0, outArgs, 0, outBuf.Length);

        return ok;
    }

    private static bool ReadSmu32(SafeFileHandle device, uint addr, out uint value)
    {
        value = 0;
        ulong[] outArgs = new ulong[1];
        if (!ExecuteFunction(device, "ioctl_read_smu_register", new ulong[] { addr }, outArgs))
            return false;
        value = unchecked((uint)outArgs[0]);
        return true;
    }

    private static bool WriteSmu32(SafeFileHandle device, uint addr, uint value)
    {
        return ExecuteFunction(device, "ioctl_write_smu_register", new ulong[] { addr, value }, Array.Empty<ulong>());
    }

    private static SmuStatus SendMp1Command(SafeFileHandle device, uint cmd, uint arg0)
    {
        if (!WaitForResponse(device, MP1_ADDR_RSP, out _))
            return SmuStatus.Failed;

        if (!WriteSmu32(device, MP1_ADDR_RSP, 0))
            return SmuStatus.Failed;

        for (uint i = 0; i < 6; i++)
        {
            uint argVal = i == 0 ? arg0 : 0u;
            if (!WriteSmu32(device, MP1_ADDR_ARG + (i * 4u), argVal))
                return SmuStatus.Failed;
        }

        if (!WriteSmu32(device, MP1_ADDR_MSG, cmd))
            return SmuStatus.Failed;

        if (!WaitForResponse(device, MP1_ADDR_RSP, out uint status))
            return SmuStatus.Failed;

        return Enum.IsDefined(typeof(SmuStatus), status) ? (SmuStatus)status : SmuStatus.Failed;
    }

    private static bool WaitForResponse(SafeFileHandle device, uint rspAddr, out uint status)
    {
        status = 0;
        for (int i = 0; i < POLL_LIMIT; i++)
        {
            if (!ReadSmu32(device, rspAddr, out status))
                return false;
            if (status != 0)
                return true;
        }
        return false;
    }

    private static Mutex? TryOpenHardwareMutex(string name)
    {
        try
        {
            var sec = new MutexSecurity();
            sec.AddAccessRule(new MutexAccessRule(
                new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                MutexRights.FullControl,
                AccessControlType.Allow));
            return new Mutex(false, name, out _);
        }
        catch
        {
            try { return Mutex.OpenExisting(name); }
            catch { return null; }
        }
    }

    private static bool TryAcquireMutex(Mutex? mutex)
    {
        if (mutex is null) return false;
        try { return mutex.WaitOne(2000); }
        catch (AbandonedMutexException) { return true; }
        catch { return false; }
    }

    private static void SafeReleaseMutex(Mutex? mutex, bool owned)
    {
        if (mutex is null || !owned) return;
        try { mutex.ReleaseMutex(); }
        catch { }
    }
}
