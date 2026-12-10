using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using VivoWave.Models;

namespace VivoWave.Services;

public sealed record WindowsPowerState(
    Guid ActiveScheme,
    Guid AcOverlay,
    Guid DcOverlay,
    int AcPerfBoostMode,
    int DcPerfBoostMode,
    int AcProcFreqMaxMhz,
    int DcProcFreqMaxMhz,
    int AcProcThrottleMinPct,
    int DcProcThrottleMinPct,
    int DcHibernateIdleSeconds);

public sealed class WindowsPowerService
{
    public static readonly Guid OverlayEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    public static readonly Guid OverlayBalanced = Guid.Empty;
    public static readonly Guid OverlayBestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    public static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    public static readonly Guid SettingPerfBoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
    public static readonly Guid SettingProcFreqMax = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");
    public static readonly Guid SettingProcThrottleMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c");

    public static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    public static readonly Guid SettingHibernateIdle = new("9d7815a6-7ee4-497e-8888-515a05f02364");
    public static readonly Guid SettingUnattendedSleep = new("7bc4a2f9-d8fc-4469-b07b-33eb785aaca0");

    public static readonly Guid SubButtons = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    public static readonly Guid SettingLidAction = new("5ca83367-6e45-459f-a27b-476b1d01c936");

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(
        IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(
        IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(
        IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(
        IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveOverlayScheme(Guid overlaySchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActualOverlayScheme(out Guid actualOverlayGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public Guid GetActiveSchemeGuid()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
        {
            try
            {
                return Marshal.PtrToStructure<Guid>(ptr);
            }
            finally
            {
                LocalFree(ptr);
            }
        }
        return new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
    }

    public WindowsPowerState ReadCurrentState()
    {
        var scheme = GetActiveSchemeGuid();
        var (acOverlay, dcOverlay) = ReadConfiguredOverlays();

        int acBoost = ReadValue(scheme, SubProcessor, SettingPerfBoostMode, isAc: true, fallback: 2);
        int dcBoost = ReadValue(scheme, SubProcessor, SettingPerfBoostMode, isAc: false, fallback: 2);
        int acFreq = ReadValue(scheme, SubProcessor, SettingProcFreqMax, isAc: true, fallback: 0);
        int dcFreq = ReadValue(scheme, SubProcessor, SettingProcFreqMax, isAc: false, fallback: 0);
        int acMin = ReadValue(scheme, SubProcessor, SettingProcThrottleMin, isAc: true, fallback: 5);
        int dcMin = ReadValue(scheme, SubProcessor, SettingProcThrottleMin, isAc: false, fallback: 5);
        int dcHib = ReadValue(scheme, SubSleep, SettingHibernateIdle, isAc: false, fallback: 0);

        return new WindowsPowerState(
            scheme, acOverlay, dcOverlay,
            acBoost, dcBoost, acFreq, dcFreq, acMin, dcMin, dcHib);
    }

    public WindowsPowerBaseline CaptureBaseline()
    {
        var s = ReadCurrentState();
        return new WindowsPowerBaseline
        {
            CapturedAtUtc = DateTime.UtcNow,
            ActiveSchemeGuid = s.ActiveScheme.ToString(),
            AcOverlayGuid = s.AcOverlay.ToString(),
            DcOverlayGuid = s.DcOverlay.ToString(),
            AcPerfBoostMode = s.AcPerfBoostMode,
            DcPerfBoostMode = s.DcPerfBoostMode,
            AcProcFreqMaxMhz = s.AcProcFreqMaxMhz,
            DcProcFreqMaxMhz = s.DcProcFreqMaxMhz,
            AcProcThrottleMinPct = s.AcProcThrottleMinPct,
            DcProcThrottleMinPct = s.DcProcThrottleMinPct,
            DcHibernateIdleSeconds = s.DcHibernateIdleSeconds,
            AcLidCloseAction = ReadAcLidCloseAction(),
            AcUnattendedSleepSeconds = ReadAcUnattendedSleepSeconds()
        };
    }

    public int ReadAcLidCloseAction() =>
        ReadValue(GetActiveSchemeGuid(), SubButtons, SettingLidAction, isAc: true, fallback: 1);

    public int ReadAcUnattendedSleepSeconds() =>
        ReadValue(GetActiveSchemeGuid(), SubSleep, SettingUnattendedSleep, isAc: true, fallback: 120);

    public (bool Success, string Message) ApplyAcClamshellSettings(int lidAction, int unattendedSleepSeconds)
    {
        try
        {
            var scheme = GetActiveSchemeGuid();
            var subBtn = SubButtons;
            var lidGuid = SettingLidAction;
            var subSleep = SubSleep;
            var unattGuid = SettingUnattendedSleep;

            uint rc1 = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subBtn, ref lidGuid, (uint)Math.Clamp(lidAction, 0, 3));
            uint rc2 = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subSleep, ref unattGuid, (uint)Math.Max(0, unattendedSleepSeconds));
            uint rcActive = PowerSetActiveScheme(IntPtr.Zero, ref scheme);

            return (rc1 == 0 && rc2 == 0 && rcActive == 0)
                ? (true, $"Clamshell AC configurado: LIDACTION={lidAction}, UNATTENDSLEEP={unattendedSleepSeconds}s.")
                : (false, $"Falha parcial no Clamshell AC (rc1={rc1}, rc2={rc2}, active={rcActive}).");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao aplicar Clamshell AC: {ex.Message}");
        }
    }

    public static (Guid Ac, Guid Dc) ReadConfiguredOverlays()
    {
        Guid ac = OverlayBalanced;
        Guid dc = OverlayBalanced;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes");
            if (key is not null)
            {
                if (key.GetValue("ActiveOverlayAcPowerScheme") is string acStr && Guid.TryParse(acStr, out var gAc))
                    ac = gAc;
                if (key.GetValue("ActiveOverlayDcPowerScheme") is string dcStr && Guid.TryParse(dcStr, out var gDc))
                    dc = gDc;
            }
        }
        catch { }

        if (ac == Guid.Empty && dc == Guid.Empty)
        {
            try
            {
                if (PowerGetActualOverlayScheme(out var actual) == 0)
                {
                    bool onAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                    if (onAc) ac = actual; else dc = actual;
                }
            }
            catch { }
        }
        return (ac, dc);
    }

    private static int ReadValue(Guid scheme, Guid sub, Guid setting, bool isAc, int fallback)
    {
        uint val;
        uint rc = isAc
            ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out val)
            : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out val);
        return rc == 0 ? unchecked((int)val) : fallback;
    }

    public (bool Success, string Message) ApplyOverlayForCurrentLine(Guid overlayGuid)
    {
        try
        {
            uint rc = PowerSetActiveOverlayScheme(overlayGuid);
            return rc == 0
                ? (true, $"Overlay de energia do Windows definido para {OverlayName(overlayGuid)}.")
                : (false, $"PowerSetActiveOverlayScheme falhou com código {rc}.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao aplicar Overlay: {ex.Message}");
        }
    }

    public (bool Success, string Message) ApplyOverlayForPowerSource(bool isAc, Guid overlayGuid)
    {
        // PowerSetActiveOverlayScheme atualiza o estado da linha atual; se o usuário quiser configurar a linha oposta,
        // gravamos no registro se elevado ou aplicamos imediatamente quando a linha coincidir.
        bool currentlyAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        if (currentlyAc == isAc)
        {
            return ApplyOverlayForCurrentLine(overlayGuid);
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes", writable: true);
            if (key is null)
                return (false, "Chave PowerSchemes não encontrada.");
            string valueName = isAc ? "ActiveOverlayAcPowerScheme" : "ActiveOverlayDcPowerScheme";
            key.SetValue(valueName, overlayGuid.ToString("D"), RegistryValueKind.String);
            return (true, $"Overlay {(isAc ? "AC (Tomada)" : "DC (Bateria)")} salvo para {OverlayName(overlayGuid)}.");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, $"Para alterar o Overlay da linha {(isAc ? "AC" : "DC")} estando na outra fonte sem alternar o cabo, execute como Administrador.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao gravar Overlay {(isAc ? "AC" : "DC")}: {ex.Message}");
        }
    }

    public (bool Success, string Message) ApplyProcessorSettings(bool isAc, int boostMode, int maxFreqMhz, int minThrottlePct)
        => ApplyProcessorSettings(GetActiveSchemeGuid(), isAc, boostMode, maxFreqMhz, minThrottlePct);

    internal (bool Success, string Message) ApplyProcessorSettings(Guid scheme, bool isAc, int boostMode, int maxFreqMhz, int minThrottlePct)
    {
        var sub = SubProcessor;
        var boostGuid = SettingPerfBoostMode;
        var freqGuid = SettingProcFreqMax;
        var minGuid = SettingProcThrottleMin;

        uint b = (uint)Math.Clamp(boostMode, 0, 6);
        uint f = (uint)Math.Max(0, maxFreqMhz);
        uint m = (uint)Math.Clamp(minThrottlePct, 0, 100);

        uint rc1 = isAc
            ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boostGuid, b)
            : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boostGuid, b);
        uint rc2 = isAc
            ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref freqGuid, f)
            : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref freqGuid, f);
        uint rc3 = isAc
            ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref minGuid, m)
            : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref minGuid, m);

        uint rcActive = scheme == GetActiveSchemeGuid() ? PowerSetActiveScheme(IntPtr.Zero, ref scheme) : 0;
        if (rc1 != 0 || rc2 != 0 || rc3 != 0 || rcActive != 0)
        {
            return (false, AppState.Instance.ShowTechnicalDetails
                ? $"Falha parcial ao gravar PPM ({(isAc ? "AC" : "DC")}): boost={rc1}, freq={rc2}, min={rc3}, active={rcActive}."
                : $"Não foi possível aplicar totalmente o perfil de energia ({(isAc ? "Tomada" : "Bateria")}).");
        }

        string lineLabel = isAc ? "na Tomada" : "na Bateria";
        string limitText = f == 0 ? "Máximo" : $"{f} MHz";
        return (true, AppState.Instance.ShowTechnicalDetails
            ? $"Configuração PPM {(isAc ? "AC" : "DC")} aplicada: Boost={BoostModeName((int)b)}, Teto={(f == 0 ? "Ilimitado" : f + " MHz")}, Mín={m}%."
            : $"Perfil de energia {lineLabel} aplicado: Turbo={BoostModeName((int)b)}, Teto={limitText}.");
    }

    public (bool Success, string Message) ApplyS0HibernateIdle(int dcMinutes)
    {
        var scheme = GetActiveSchemeGuid();
        var sub = SubSleep;
        var hib = SettingHibernateIdle;
        uint seconds = (uint)Math.Max(0, dcMinutes * 60);

        uint rc = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref hib, seconds);
        uint rcActive = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        if (rc == 0 && rcActive == 0)
        {
            return (true, dcMinutes <= 0
                ? "Hibernação automática na bateria desativada (0 min)."
                : AppState.Instance.ShowTechnicalDetails
                    ? $"Hibernação automática S0 na bateria configurada para {dcMinutes} min."
                    : $"Hibernação automática na bateria configurada para {dcMinutes} minutos.");
        }
        return (false, AppState.Instance.ShowTechnicalDetails
            ? $"Falha ao configurar HIBERNATEIDLE (rc={rc}, active={rcActive})."
            : "Não foi possível configurar o tempo de hibernação na bateria.");
    }

    public (bool Success, string Message) UnhideAdvancedPowerSettings()
    {
        try
        {
            var r1 = RunPowerCfg($"/attributes SUB_PROCESSOR {SettingPerfBoostMode:D} -ATTRIB_HIDE");
            var r2 = RunPowerCfg($"/attributes SUB_PROCESSOR {SettingProcFreqMax:D} -ATTRIB_HIDE");
            return (r1 == 0 && r2 == 0)
                ? (true, "Opções PERFBOOSTMODE e PROCFREQMAX desocultadas nas Opções de Energia do Windows.")
                : (false, $"powercfg retornou códigos {r1} / {r2}. Execute como Administrador se necessário.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao executar powercfg: {ex.Message}");
        }
    }

    public (bool Success, string Message) RestoreBaseline(WindowsPowerBaseline baseline)
    {
        var scheme = GetActiveSchemeGuid();
        if (!string.IsNullOrWhiteSpace(baseline.ActiveSchemeGuid) && !Guid.TryParse(baseline.ActiveSchemeGuid, out scheme))
            return (false, "O plano de energia salvo é inválido.");

        var failures = new List<string>();
        var rAc = ApplyProcessorSettings(scheme, true, baseline.AcPerfBoostMode, baseline.AcProcFreqMaxMhz, baseline.AcProcThrottleMinPct);
        var rDc = ApplyProcessorSettings(scheme, false, baseline.DcPerfBoostMode, baseline.DcProcFreqMaxMhz, baseline.DcProcThrottleMinPct);
        if (!rAc.Success) failures.Add(rAc.Message);
        if (!rDc.Success) failures.Add(rDc.Message);

        var sub = SubSleep;
        var hib = SettingHibernateIdle;
        if (PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref hib, (uint)Math.Max(0, baseline.DcHibernateIdleSeconds)) != 0)
            failures.Add("Tempo de hibernação na bateria.");
        if (baseline.AcLidCloseAction is int lid && baseline.AcUnattendedSleepSeconds is int unatt)
        {
            if (!ApplyAcClamshellSettings(lid, unatt).Success)
                failures.Add("Modo tampa fechada em monitor externo.");
        }
        if (PowerSetActiveScheme(IntPtr.Zero, ref scheme) != 0)
            failures.Add("Ativação do plano de energia salvo.");

        var (currentAc, currentDc) = ReadConfiguredOverlays();
        if (!Guid.TryParse(baseline.AcOverlayGuid, out var acOv) || (acOv != currentAc && !ApplyOverlayForPowerSource(true, acOv).Success))
            failures.Add("Modo de energia na tomada.");
        if (!Guid.TryParse(baseline.DcOverlayGuid, out var dcOv) || (dcOv != currentDc && !ApplyOverlayForPowerSource(false, dcOv).Success))
            failures.Add("Modo de energia na bateria.");

        return failures.Count == 0
            ? (true, "Configurações de energia restauradas.")
            : (false, $"Não foi possível restaurar tudo. {string.Join(" ", failures)}");
    }

    private static int RunPowerCfg(string args)
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "powercfg.exe",
            Arguments = args,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        proc?.WaitForExit(5000);
        return proc?.ExitCode ?? -1;
    }

    public static string OverlayName(Guid g)
    {
        if (g == OverlayEfficiency) return "Melhor Eficiência";
        if (g == OverlayBestPerformance) return "Melhor Desempenho";
        if (g == OverlayBalanced) return "Equilibrado";
        return g.ToString();
    }

    public static string BoostModeName(int mode) => mode switch
    {
        0 => "Desativado (Econômico)",
        1 => "Habilitado",
        2 => "Máximo (Agressivo)",
        3 => "Equilibrado (Eficiente)",
        4 => "Eficiente Rápido",
        5 => "Agressivo em Base",
        6 => "Eficiente em Base",
        _ => $"Outro ({mode})"
    };
}
