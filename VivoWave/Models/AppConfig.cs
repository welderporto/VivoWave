using System.Text.Json.Serialization;

namespace VivoWave.Models;

public sealed class PowerProfilePreset
{
    public int AcpiMode { get; set; } = 0; // 0=Padrão, 1=Sussurro, 2=Desempenho
    public string WindowsOverlayGuid { get; set; } = "00000000-0000-0000-0000-000000000000";
    public int PerfBoostMode { get; set; } = 2; // 0=Desabilitado, 2=Agressivo, 3=Eficiente, 4=Eficiente Agressivo
    public int ProcFreqMaxMhz { get; set; } = 0; // 0 = ilimitado
    public int ProcThrottleMinPct { get; set; } = 5;
}

public sealed class GameProfileRule
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty; // sem .exe ou com .exe (normalizado na comparação)
    public int AcpiMode { get; set; } = 2; // Desempenho
    public string WindowsOverlayGuid { get; set; } = "ded574b5-45a0-4f42-8737-46345c09c238";
    public int PerfBoostMode { get; set; } = 2;
    public int ProcFreqMaxMhz { get; set; } = 0;
    public bool ThrottleBackgroundProcesses { get; set; } = false;

    [JsonIgnore]
    public string FriendlyAcpiName => AcpiMode switch
    {
        1 => "Silencioso",
        2 => "Desempenho",
        _ => "Equilibrado"
    };

    [JsonIgnore]
    public string FriendlySummary =>
        $"{ProcessName} • Ventoinha: {FriendlyAcpiName} • {(ProcFreqMaxMhz > 0 ? $"Teto {ProcFreqMaxMhz} MHz" : "Velocidade máxima")}";
}

public sealed class EcoQoSRule
{
    public string ProcessName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

public sealed class WindowsPowerBaseline
{
    public DateTime CapturedAtUtc { get; set; } = DateTime.UtcNow;
    public string ActiveSchemeGuid { get; set; } = string.Empty;
    public string AcOverlayGuid { get; set; } = string.Empty;
    public string DcOverlayGuid { get; set; } = string.Empty;
    public int AcPerfBoostMode { get; set; }
    public int DcPerfBoostMode { get; set; }
    public int AcProcFreqMaxMhz { get; set; }
    public int DcProcFreqMaxMhz { get; set; }
    public int AcProcThrottleMinPct { get; set; }
    public int DcProcThrottleMinPct { get; set; }
    public int DcHibernateIdleSeconds { get; set; }
    public int? AcLidCloseAction { get; set; }
    public int? AcUnattendedSleepSeconds { get; set; }
}

public sealed class AppConfig
{
    public bool ExclusiveModeEnabled { get; set; } = false;
    public bool AutoAcDcSwitchEnabled { get; set; } = false;
    public bool StartupReapplyBatteryLimit { get; set; } = false;
    public bool OnboardingCompleted { get; set; } = false;
    public bool ShowTechnicalDetails { get; set; } = false;
    public string ThemeMode { get; set; } = "System";
    public string TrayIconMode { get; set; } = "Logo";
    public bool AutoRefreshRateEnabled { get; set; } = false;
    public int AcRefreshRateHz { get; set; } = 0;
    public int DcRefreshRateHz { get; set; } = 60;
    public int KeyboardBacklightLevel { get; set; } = 0;
    public bool PanelOverdriveEnabled { get; set; } = true;
    public int FlickerFreeDimmingPct { get; set; } = 100;
    public bool? BootSoundEnabled { get; set; } = null;
    public string GpuModePreference { get; set; } = "Standard";

    public bool OverlayEnabled { get; set; } = false;
    public string OverlayMode { get; set; } = "Default";
    public int OverlayScalePercent { get; set; } = 100;
    public int OverlayOpacityPercent { get; set; } = 82;
    public double OverlayLeft { get; set; } = 18;
    public double OverlayTop { get; set; } = 18;
    public bool OverlayGameOnly { get; set; } = false;
    public bool OverlayShowBattery { get; set; } = true;
    public bool OverlayShowFps { get; set; } = true;
    public bool OverlayShowOnePercentLow { get; set; } = true;
    public bool OverlayShowCpu { get; set; } = true;
    public bool OverlayShowGpu { get; set; } = true;
    public bool OverlayShowFans { get; set; } = true;
    public bool OverlayShowChart { get; set; } = true;
    public bool OverlayShowPower { get; set; } = true;
    public bool OverlayShowUsage { get; set; } = true;
    public bool OverlayShowClocks { get; set; } = true;
    public bool OverlayShowRam { get; set; } = true;
    public bool OverlayShowVram { get; set; } = true;
    public bool OverlayShowDisk { get; set; } = true;
    public bool OverlayShowNetwork { get; set; } = true;

    public bool ExternalMonitorClamshellEnabled { get; set; } = true;
    public bool AutoDetectGamesEnabled { get; set; } = false;
    public int AutoGameAcpiMode { get; set; } = 2;
    public string AutoGameOverlayGuid { get; set; } = "ded574b5-45a0-4f42-8737-46345c09c238";
    public int AutoGameBoostMode { get; set; } = 2;
    public bool AutoGameThrottleBackground { get; set; } = true;
    public Guid? PendingGameAcOverlay { get; set; }
    public Guid? PendingGameDcOverlay { get; set; }

    public PowerProfilePreset AcProfile { get; set; } = new()
    {
        AcpiMode = 0,
        WindowsOverlayGuid = "00000000-0000-0000-0000-000000000000",
        PerfBoostMode = 3,
        ProcFreqMaxMhz = 0,
        ProcThrottleMinPct = 5
    };

    public PowerProfilePreset DcProfile { get; set; } = new()
    {
        AcpiMode = 1,
        WindowsOverlayGuid = "961cc777-2547-4f9d-8174-7d86181b8a7a",
        PerfBoostMode = 3,
        ProcFreqMaxMhz = 3500,
        ProcThrottleMinPct = 5
    };

    public int BatteryLimitPct { get; set; } = 80;
    public bool Custom60Validated { get; set; } = false;
    public DateTime? OneTimeFullChargeUntilUtc { get; set; }
    public int S0HibernateIdleMinutesDc { get; set; } = 0;

    public bool FnLockEnabled { get; set; } = false;
    public bool FnLockInverted { get; set; } = false;
    public string FnF12Action { get; set; } = "OpenApp";
    public string FnF12CustomCommand { get; set; } = string.Empty;
    public string SplendidMode { get; set; } = "Normal";

    public int AlertOverheatTempC { get; set; } = 90;
    public bool AlertFanStallEnabled { get; set; } = true;
    public bool CsvLoggingEnabled { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;

    public bool EnablePawnIoOptional { get; set; } = false;
    public int PawnTctlCapC { get; set; } = 85;
    public int PawnStapmW { get; set; } = 20;
    public int PawnSlowPptW { get; set; } = 22;
    public int PawnFastPptW { get; set; } = 25;
    public int PawnApuSkinTempC { get; set; } = 48;
    public string PawnPowerBias { get; set; } = "Auto";
    public bool PawnAutoReapplyEnabled { get; set; } = false;
    public int PawnReapplySec { get; set; } = 30;
    public string PawnRyzenSmuBinPath { get; set; } = string.Empty;

    public string ActiveApuPreset { get; set; } = "Default";
    public bool AdaptiveModeEnabled { get; set; } = false;
    public int AdaptiveTargetTempC { get; set; } = 80;
    public int AdaptiveMinFreqMhz { get; set; } = 2200;
    public int AdaptiveMaxFreqMhz { get; set; } = 4200;
    public int AdaptiveMinPowerW { get; set; } = 12;
    public int AdaptiveMaxPowerW { get; set; } = 25;
    public int AdaptiveIntervalSec { get; set; } = 3;

    public List<GameProfileRule> GameProfiles { get; set; } = new();
    public List<EcoQoSRule> EcoQoSProcesses { get; set; } = new();
    public WindowsPowerBaseline? BaselineSnapshot { get; set; }

    public string AnonymousInstallationId { get; set; } = string.Empty;
    public string DeviceSignatureId { get; set; } = string.Empty;
    public bool HighPowerRiskAccepted { get; set; } = false;
    public DateTime? HighPowerRiskAcceptedAtUtc { get; set; }
    public bool TermsAccepted { get; set; } = false;
    public string TermsAcceptedVersion { get; set; } = string.Empty;
    public DateTime? TermsAcceptedAtUtc { get; set; }
    public bool CloudDiagnosticsEnabled { get; set; } = true;

    public string LastKnownLatestVersion { get; set; } = string.Empty;
    public string LastKnownReleaseUrl { get; set; } = string.Empty;
    public string LastKnownSetupUrl { get; set; } = string.Empty;
}
