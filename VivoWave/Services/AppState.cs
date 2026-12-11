using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using VivoWave.Models;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace VivoWave.Services;

public sealed class AppState : IDisposable
{
    public static AppState Instance { get; } = new();

    public ConfigService Config { get; }
    public AtkAcpiService AtkAcpi { get; }
    public WindowsPowerService WindowsPower { get; }
    public AsusServicesManager AsusServices { get; }
    public TelemetryService Telemetry { get; }
    public EcoQoSService EcoQoS { get; }
    public GameDiscoveryService GameDiscovery { get; }
    public GameWatcherService GameWatcher { get; }
    public SplendidAndHotkeyService SplendidAndHotkeys { get; }
    public PawnIoOptionalService PawnIo { get; }
    public ApuTuningService ApuTuning { get; }
    public ExternalMonitorService ExternalMonitor { get; }
    public DisplayRefreshService DisplayRefresh { get; }
    public PresentationModeService PresentationMode { get; }
    public FlickerFreeDimmingService FlickerFreeDimming { get; }
    public GpuTelemetryService GpuTelemetry { get; }
    public MetricsOverlayService MetricsOverlay { get; }
    public AsusDriverUpdatesService AsusDriverUpdates { get; }
    public AsusPeripheralsService AsusPeripherals { get; }
    public SupabaseTelemetryService SupabaseTelemetry { get; }
    public SystemHardwareInfo Hardware { get; private set; }
    public TrayAndStartupService Tray { get; }

    public string? StartupOpenTab { get; set; }
    public string? LastOpenTab { get; set; }
    public string? StartupPendingAction { get; set; }
    public bool SuppressAutoUpdateCheck { get; set; }
    private string? _pendingActionMessage;

    public bool SessionOnlyExclusiveMode { get; private set; }
    public bool IsExclusiveModeActive => Config.Current.ExclusiveModeEnabled || SessionOnlyExclusiveMode;

    public bool IsExclusiveModeReallyActive()
    {
        if (!IsExclusiveModeActive)
            return false;

        int installed = AsusServices.CountInstalledMyAsusServices();
        return installed == 0 || AsusServices.CountRunningMyAsusServices() == 0;
    }

    public bool ShowTechnicalDetails => _transientTechOverride ?? Config.Current.ShowTechnicalDetails;
    private bool? _transientTechOverride;
    private string? _transientThemeOverride;
    public event System.Action<bool>? TechnicalDetailsChanged;
    public event System.Action? ReplayOnboardingRequested;
    public event System.Action<string>? ThemeChanged;

    private bool _initializedGui;

    private AppState()
    {
        Config = new ConfigService();
        AtkAcpi = new AtkAcpiService();
        WindowsPower = new WindowsPowerService();
        AsusServices = new AsusServicesManager();
        Telemetry = new TelemetryService(AtkAcpi, Config);
        EcoQoS = new EcoQoSService();
        GameDiscovery = new GameDiscoveryService();
        GameWatcher = new GameWatcherService(Config, AtkAcpi, WindowsPower, EcoQoS, GameDiscovery);
        SplendidAndHotkeys = new SplendidAndHotkeyService(Config, AtkAcpi, WindowsPower);
        PawnIo = new PawnIoOptionalService();
        ExternalMonitor = new ExternalMonitorService(Config, WindowsPower);
        ApuTuning = new ApuTuningService(Config, AtkAcpi, WindowsPower, Telemetry, PawnIo, ExternalMonitor);
        DisplayRefresh = new DisplayRefreshService(Config);
        PresentationMode = new PresentationModeService(AtkAcpi, WindowsPower, EcoQoS, ExternalMonitor);
        FlickerFreeDimming = new FlickerFreeDimmingService();
        GpuTelemetry = new GpuTelemetryService(AtkAcpi);
        MetricsOverlay = new MetricsOverlayService(Config, Telemetry, GpuTelemetry, GameWatcher);
        AsusDriverUpdates = new AsusDriverUpdatesService();
        AsusPeripherals = new AsusPeripheralsService();
        Hardware = HardwareInfoService.Detect();
        SupabaseTelemetry = new SupabaseTelemetryService(Config, Hardware);
        Tray = new TrayAndStartupService(Config, AtkAcpi);
    }

    public void InitializeForGui()
    {
        if (_initializedGui) return;
        _initializedGui = true;

        // Somente leitura na primeira inicialização para salvar o snapshot original do Windows
        if (Config.Current.BaselineSnapshot is null)
        {
            var baseline = WindowsPower.CaptureBaseline();
            Config.Update(c => c.BaselineSnapshot = baseline);
        }

        Telemetry.SnapshotUpdated += Tray.UpdateSnapshot;

        Telemetry.AlertTriggered += alert =>
        {
            Tray.ShowBalloon(alert.Title, alert.Message);
        };

        Tray.FanModeSelectedFromTray += mode => IsExclusiveModeActive
            ? AtkAcpi.SetFanMode(mode)
            : (false, "Ative o Controle Completo na tela Início.");

        Tray.BatteryLimitSelectedFromTray += pct =>
        {
            if (!IsExclusiveModeActive)
                return (false, "Ative o Controle Completo na tela Início.");

            var res = AtkAcpi.SetBatteryLimit(pct, Config.Current.Custom60Validated, AsusServicesManager.IsAdministrator());
            if (res.Success)
            {
                Config.Update(c =>
                {
                    c.BatteryLimitPct = pct;
                    c.OneTimeFullChargeUntilUtc = null;
                });
            }
            return res;
        };
        Tray.PresentationModeToggleRequested += () => PresentationMode.Toggle();
        Tray.OverlayToggleRequested += () => MetricsOverlay.SetEnabled(!MetricsOverlay.IsEnabled);
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnSystemPowerModeChangedForGpu;

        Telemetry.Start();
        ApuTuning.Start();
        GameWatcher.Start();
        SplendidAndHotkeys.Start();
        ExternalMonitor.Start();
        ExternalMonitor.StartLidMonitoring();
        DisplayRefresh.Start();
        MetricsOverlay.Start();
        AsusPeripherals.Start();
        if (Config.Current.FlickerFreeDimmingPct is >= 50 and < 100)
            FlickerFreeDimming.ApplyPercent(Config.Current.FlickerFreeDimmingPct);
        EvaluateOptimizedGpuMode();
        Tray.InitializeTray();
        if (Config.Current.ExclusiveModeEnabled && AsusServicesManager.IsAdministrator() && AsusServices.CountRunningMyAsusServices() > 0)
        {
            _ = AsusServices.PauseMyAsusServices(persistManualStartup: true);
        }
        Tray.MaybeReapplyBatteryOnStartup();

        if (SupabaseTelemetry.CanSend)
        {
            _ = SupabaseTelemetry.SendEventAsync("app_start", new Dictionary<string, object?>
            {
                ["admin"] = AsusServicesManager.IsAdministrator(),
                ["atk_connected"] = AtkAcpi.IsDriverConnected(),
                ["pawn_installed"] = PawnIo.IsPawnIoInstalled(),
                ["exclusive_mode"] = IsExclusiveModeActive,
                ["has_paused_asus"] = AsusServices.HasPausedMyAsusServices(),
                ["device_id"] = SupabaseTelemetry.GetOrCreateDeviceSignatureId(),
                ["high_power_signed"] = Config.Current.HighPowerRiskAccepted
            });
        }

        if (Config.Current.HighPowerRiskAccepted)
        {
            var cfg = Config.Current;
            var exceeded = new List<string>();
            if (cfg.EnablePawnIoOptional)
                exceeded.AddRange(PawnIoOptionalService.GetExceededSafeLimits(
                    cfg.PawnTctlCapC, cfg.PawnStapmW, cfg.PawnSlowPptW, cfg.PawnFastPptW, cfg.PawnApuSkinTempC));
            if (cfg.AdaptiveModeEnabled)
                exceeded.AddRange(PawnIoOptionalService.GetExceededAdaptiveSafeLimits(
                    cfg.AdaptiveTargetTempC, cfg.AdaptiveMaxPowerW));

            if (exceeded.Count > 0)
            {
                var smuLimits = new SmuSafeLimits(
                    cfg.PawnTctlCapC, cfg.PawnStapmW, cfg.PawnSlowPptW,
                    cfg.PawnFastPptW, cfg.PawnApuSkinTempC, cfg.PawnPowerBias);
                _ = SupabaseTelemetry.ReportHighPowerOverrideAsync(
                    "startup_active_override", exceeded, smuLimits,
                    cfg.AdaptiveTargetTempC, cfg.AdaptiveMaxPowerW);
            }
        }
    }

    private void OnSystemPowerModeChangedForGpu(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.StatusChange)
            EvaluateOptimizedGpuMode();
    }

    public void EvaluateOptimizedGpuMode()
    {
        if (!string.Equals(Config.Current.GpuModePreference, "Optimized", StringComparison.OrdinalIgnoreCase))
            return;
        if (!AtkAcpi.SupportsGpuEco() || !IsExclusiveModeActive)
            return;
        bool onAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        AtkAcpi.SetGpuEco(!onAc);
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    public int RunReadOnlyVerification()
    {
        try { AttachConsole(-1); } catch { }

        bool atkConnected = AtkAcpi.IsDriverConnected();
        var acpiDiag = AtkAcpi.RunReadOnlyDiagnostics();
        var telemetry = Telemetry.CollectOnce();
        AsusPeripherals.ScanNow();
        var powerState = WindowsPower.ReadCurrentState();
        var services = AsusServices.GetStatuses();
        bool pawnInstalled = PawnIo.IsPawnIoInstalled();
        string? pawnVersion = PawnIo.GetInstalledVersion();
        bool ryzenSmuBinFound = PawnIo.ResolveRyzenSmuBinPath(Config.Current.PawnRyzenSmuBinPath) is not null;
        var instability = ApuTuning.ScanRecentInstabilityEvents(72);
        bool autoStart = Tray.IsAutoStartTaskRegistered();

        var report = new
        {
            Timestamp = DateTime.Now,
            IsAdministrator = AsusServicesManager.IsAdministrator(),
            Hardware = new
            {
                Hardware.DisplayModel,
                Hardware.RawModel,
                Hardware.CpuName,
                Hardware.BiosVersion,
                Hardware.IsAsus,
                Hardware.IsAmdCpu,
                Hardware.IsIntelCpu,
                ThermalEndpoint = AtkAcpi.DetectedThermalEndpointLabel
            },
            AtkAcpiConnected = atkConnected,
            TelemetryBackend = Telemetry.TelemetryBackendSummary,
            GpuFanSupported = AtkAcpi.SupportsGpuFan(),
            MidFanSupported = AtkAcpi.SupportsMidFan(),
            KeyboardBacklightSupported = AtkAcpi.SupportsKeyboardBacklight(),
            GpuEcoSupported = AtkAcpi.SupportsGpuEco(),
            GpuMuxSupported = AtkAcpi.SupportsGpuMux(),
            PanelOverdriveSupported = AtkAcpi.SupportsPanelOverdrive(),
            BootSoundSupported = AtkAcpi.SupportsBootSound(),
            LaptopAuraSupported = AsusPeripherals.SupportsLaptopAura,
            DetectedAsusPeripheralsCount = AsusPeripherals.DeviceCount,
            OverlayAvailable = true,
            OverlayFpsBackend = MetricsOverlay.FpsBackendStatus,
            DisplayRefreshRates = DisplayRefreshService.GetCurrentDisplayInfo(),
            Telemetry = telemetry,
            WindowsPower = new
            {
                ActiveScheme = powerState.ActiveScheme.ToString(),
                AcOverlay = WindowsPowerService.OverlayName(powerState.AcOverlay),
                DcOverlay = WindowsPowerService.OverlayName(powerState.DcOverlay),
                AcPerfBoostMode = WindowsPowerService.BoostModeName(powerState.AcPerfBoostMode),
                DcPerfBoostMode = WindowsPowerService.BoostModeName(powerState.DcPerfBoostMode),
                powerState.AcProcFreqMaxMhz,
                powerState.DcProcFreqMaxMhz,
                powerState.AcProcThrottleMinPct,
                powerState.DcProcThrottleMinPct,
                powerState.DcHibernateIdleSeconds
            },
            AsusServices = services,
            AcpiDiagnostics = acpiDiag,
            ApuTuning = new
            {
                Config.Current.ActiveApuPreset,
                Config.Current.AdaptiveModeEnabled,
                Config.Current.EnablePawnIoOptional,
                PawnIoInstalled = pawnInstalled,
                PawnIoVersion = pawnVersion,
                RyzenSmuBinFound = ryzenSmuBinFound,
                InstabilityScan72h = instability
            },
            Config.Current.OnboardingCompleted,
            Config.Current.ShowTechnicalDetails,
            Config.Current.ThemeMode,
            Config.Current.TrayIconMode,
            Config.Current.AutoRefreshRateEnabled,
            Config.Current.ExternalMonitorClamshellEnabled,
            ExternalMonitorDetected = ExternalMonitorService.DetectExternalMonitor().HasExternalMonitor,
            LidClosed = ExternalMonitor.IsLidClosed,
            Config.Current.AutoDetectGamesEnabled,
            PawnIoInstalled = pawnInstalled,
            AutoStartTaskRegistered = autoStart,
            InstalledIcmProfiles = SplendidAndHotkeys.ListInstalledIcmProfiles(),
            SplendidExeFound = SplendidAndHotkeys.FindAsusSplendidExe() is not null
        };

        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        string outPath = Path.Combine(Path.GetTempPath(), "vivowave_verify.json");
        File.WriteAllText(outPath, json);

        Console.WriteLine($"VivoWave --verify-readonly OK -> {outPath}");
        Console.WriteLine($"ATKACPI={atkConnected}, RPM={telemetry.CpuFanRpm}, FanMode={telemetry.AcpiFanMode}, TempC={telemetry.CpuTempC}, BatHealth={telemetry.BatteryHealthPct}%, Cycles={telemetry.BatteryCycles}, PawnIO={pawnInstalled}");
        return 0;
    }

    public void SetShowTechnicalDetails(bool show, bool persist = true)
    {
        if (persist)
        {
            _transientTechOverride = null;
            Config.Update(c => c.ShowTechnicalDetails = show);
        }
        else
        {
            _transientTechOverride = show;
        }
        TechnicalDetailsChanged?.Invoke(show);
    }

    public string CurrentThemeMode => _transientThemeOverride ?? Config.Current.ThemeMode;

    public void SetThemeMode(string mode, bool persist = true)
    {
        string normalized = mode switch
        {
            "Dark" => "Dark",
            "Light" => "Light",
            _ => "System"
        };

        if (persist)
        {
            _transientThemeOverride = null;
            Config.Update(c => c.ThemeMode = normalized);
        }
        else
        {
            _transientThemeOverride = normalized;
        }

        ApplyConfiguredTheme();
        ThemeChanged?.Invoke(normalized);
    }

    public void ApplyConfiguredTheme()
    {
        bool useLight = CurrentThemeMode switch
        {
            "Light" => true,
            "Dark" => false,
            _ => IsWindowsLightTheme()
        };

        var appTheme = useLight ? ApplicationTheme.Light : ApplicationTheme.Dark;
        try
        {
            ApplicationThemeManager.Apply(appTheme, WindowBackdropType.None, updateAccent: false);
            ApplicationAccentColorManager.Apply(System.Windows.Media.Color.FromRgb(14, 165, 233), appTheme);
        }
        catch { }

        UpdateDynamicBrushes(useLight);
    }

    private static bool IsWindowsLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int val)
                return val != 0;
        }
        catch { }
        return false;
    }

    private static void UpdateDynamicBrushes(bool light)
    {
        var app = System.Windows.Application.Current;
        if (app is null) return;
        var res = app.Resources;

        void SetBrush(string key, byte a, byte r, byte g, byte b)
        {
            var br = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
            br.Freeze();
            res[key] = br;
        }

        if (light)
        {
            SetBrush("VivoWindowBgBrush", 255, 243, 246, 250);
            SetBrush("VivoPrimaryTextBrush", 255, 15, 23, 42);
            SetBrush("VivoSecondaryTextBrush", 255, 71, 85, 105);
            SetBrush("VivoSurfaceBrush", 242, 255, 255, 255);
            SetBrush("VivoSurfaceBorderBrush", 255, 213, 220, 230);
            SetBrush("VivoNavDockBrush", 215, 241, 245, 249);
            SetBrush("VivoSidebarBrush", 215, 241, 245, 249);
            SetBrush("VivoRightRailBrush", 232, 248, 250, 252);
            SetBrush("VivoTrayBrush", 255, 248, 250, 252);
            SetBrush("VivoNavActiveBgBrush", 34, 2, 132, 199);
            SetBrush("VivoNavActiveBorderBrush", 255, 2, 132, 199);
            SetBrush("VivoNavActiveTextBrush", 255, 3, 105, 161);
            SetBrush("VivoWarnBgBrush", 38, 245, 158, 11);
            SetBrush("VivoWarnBorderBrush", 180, 217, 119, 6);
            SetBrush("VivoInfoBgBrush", 28, 2, 132, 199);
            SetBrush("VivoInfoBorderBrush", 110, 2, 132, 199);
            SetBrush("VivoSuccessBgBrush", 28, 22, 163, 74);
            SetBrush("VivoSuccessBorderBrush", 110, 22, 163, 74);
            SetBrush("VivoRowHoverBrush", 16, 15, 23, 42);
            SetBrush("VivoChartGridBrush", 35, 15, 23, 42);
            res["TextFillColorPrimaryBrush"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42));
            res["TextFillColorSecondaryBrush"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105));
            res["TextOnAccentFillColorPrimaryBrush"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.White);
        }
        else
        {
            SetBrush("VivoWindowBgBrush", 255, 13, 17, 23);
            SetBrush("VivoPrimaryTextBrush", 255, 248, 250, 252);
            SetBrush("VivoSecondaryTextBrush", 255, 148, 163, 184);
            SetBrush("VivoSurfaceBrush", 204, 27, 34, 44);
            SetBrush("VivoSurfaceBorderBrush", 38, 255, 255, 255);
            SetBrush("VivoNavDockBrush", 188, 18, 23, 31);
            SetBrush("VivoSidebarBrush", 188, 18, 23, 31);
            SetBrush("VivoRightRailBrush", 198, 20, 26, 35);
            SetBrush("VivoTrayBrush", 255, 22, 27, 34);
            SetBrush("VivoNavActiveBgBrush", 44, 56, 189, 248);
            SetBrush("VivoNavActiveBorderBrush", 255, 56, 189, 248);
            SetBrush("VivoNavActiveTextBrush", 255, 56, 189, 248);
            SetBrush("VivoWarnBgBrush", 48, 245, 158, 11);
            SetBrush("VivoWarnBorderBrush", 140, 245, 158, 11);
            SetBrush("VivoInfoBgBrush", 38, 14, 165, 233);
            SetBrush("VivoInfoBorderBrush", 110, 56, 189, 248);
            SetBrush("VivoSuccessBgBrush", 38, 34, 197, 94);
            SetBrush("VivoSuccessBorderBrush", 110, 74, 222, 128);
            SetBrush("VivoRowHoverBrush", 22, 255, 255, 255);
            SetBrush("VivoChartGridBrush", 35, 255, 255, 255);
            res["TextFillColorPrimaryBrush"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 250, 252));
            res["TextFillColorSecondaryBrush"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
            res["TextOnAccentFillColorPrimaryBrush"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.White);
        }
    }

    public void SetPendingActionMessage(string message) => _pendingActionMessage = message;

    public string? ConsumePendingActionMessage()
    {
        var msg = _pendingActionMessage;
        _pendingActionMessage = null;
        return msg;
    }

    public bool RequestElevationAndExit(string? pendingAction, string? targetTab)
    {
        if (!AsusServicesManager.RestartAsAdministrator(pendingAction, targetTab))
            return false;

        if (System.Windows.Application.Current?.MainWindow is VivoWave.Views.MainWindow mw)
            mw.ForceExit(shutdownApp: true);
        else
            System.Windows.Application.Current?.Shutdown();

        return true;
    }

    public (bool Success, string Message) ActivateExclusiveMode(bool always)
    {
        var res = AsusServices.PauseMyAsusServices(persistManualStartup: always);
        if (!res.Success)
            return res;

        if (always)
        {
            SessionOnlyExclusiveMode = false;
            Config.Update(c => c.ExclusiveModeEnabled = true);
            SplendidAndHotkeys.RefreshExclusiveWatcherState(true);
            _ = SupabaseTelemetry.SendEventAsync("exclusive_mode_changed", new Dictionary<string, object?> { ["active"] = true, ["always"] = true });
            var startupRes = Tray.SetAutoStartTask(true);
            return startupRes.Success
                ? (true, $"{res.Message} Inicialização com o Windows ativada.")
                : (true, $"{res.Message} Aviso na inicialização: {startupRes.Message}");
        }

        SessionOnlyExclusiveMode = true;
        Config.Update(c => c.ExclusiveModeEnabled = false);
        SplendidAndHotkeys.RefreshExclusiveWatcherState(true);
        _ = SupabaseTelemetry.SendEventAsync("exclusive_mode_changed", new Dictionary<string, object?> { ["active"] = true, ["always"] = false });
        return (true, "Controle Completo ativado apenas para esta sessão (até fechar o VivoWave ou reiniciar o computador).");
    }

    public (bool Success, string Message) DeactivateExclusiveMode()
    {
        var res = AsusServices.RestoreMyAsusServices();
        SessionOnlyExclusiveMode = false;
        if (res.Success)
        {
            Config.Update(c => c.ExclusiveModeEnabled = false);
            SplendidAndHotkeys.RefreshExclusiveWatcherState(false);
            _ = SupabaseTelemetry.SendEventAsync("exclusive_mode_changed", new Dictionary<string, object?> { ["active"] = false });
        }
        return res;
    }

    public void ApplyImportedConfig()
    {
        _transientTechOverride = null;
        _transientThemeOverride = null;
        ApplyConfiguredTheme();
        TechnicalDetailsChanged?.Invoke(Config.Current.ShowTechnicalDetails);
        ThemeChanged?.Invoke(Config.Current.ThemeMode);
        Tray.RefreshTrayIcon();
        ExternalMonitor.EvaluateNow();
        DisplayRefresh.EvaluateNow();
        FlickerFreeDimming.ApplyPercent(Config.Current.FlickerFreeDimmingPct);
        MetricsOverlay.SetEnabled(Config.Current.OverlayEnabled);
    }

    public void RequestReplayOnboarding() => ReplayOnboardingRequested?.Invoke();

    public void Dispose()
    {
        MemoryHelper.StopIdleTrayWatchdog();
        try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnSystemPowerModeChangedForGpu; } catch { }
        if (SessionOnlyExclusiveMode && AsusServicesManager.IsAdministrator())
        {
            SessionOnlyExclusiveMode = false;
            try { AsusServices.RestoreMyAsusServices(); } catch { }
        }
        MetricsOverlay.Dispose();
        AsusPeripherals.Dispose();
        GpuTelemetry.Dispose();
        FlickerFreeDimming.Dispose();
        PresentationMode.Dispose();
        DisplayRefresh.Dispose();
        Tray.Dispose();
        ExternalMonitor.Dispose();
        SplendidAndHotkeys.Dispose();
        GameWatcher.Dispose();
        ApuTuning.Dispose();
        Telemetry.Dispose();
        SupabaseTelemetry.Dispose();
    }
}
