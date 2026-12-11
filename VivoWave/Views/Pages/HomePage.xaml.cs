using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using VivoWave.Models;
using VivoWave.Services;
using Wpf.Ui.Controls;

namespace VivoWave.Views.Pages;

public partial class HomePage : Page
{
    private static SolidColorBrush Freeze(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    private static readonly SolidColorBrush BrushGreen = Freeze(255, 74, 222, 128);
    private static readonly SolidColorBrush BrushYellow = Freeze(255, 251, 191, 36);
    private static readonly SolidColorBrush BrushOrange = Freeze(255, 245, 158, 11);
    private static readonly SolidColorBrush BrushHotOrange = Freeze(255, 249, 115, 22);
    private static readonly SolidColorBrush BrushTempOrange = Freeze(255, 251, 146, 60);
    private static readonly SolidColorBrush BrushTempFill = Freeze(40, 251, 146, 60);
    private static readonly SolidColorBrush BrushRed = Freeze(255, 239, 68, 68);
    private static readonly SolidColorBrush BrushBlue = Freeze(255, 56, 189, 248);
    private static readonly SolidColorBrush BrushBlueFill = Freeze(40, 56, 189, 248);
    private static readonly SolidColorBrush BrushPurple = Freeze(255, 167, 139, 250);

    private MainWindow? _subscribedWindow;

    public HomePage()
    {
        InitializeComponent();
        InitializeGaugeTracks();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        HomeTempSparkCanvas.SizeChanged += (_, _) => RedrawSparklines();
        HomeFanSparkCanvas.SizeChanged += (_, _) => RedrawSparklines();
    }

    private void InitializeGaugeTracks()
    {
        GaugeTempTrack.Data = BuildArcGeometry(1.0);
        GaugeFanTrack.Data = BuildArcGeometry(1.0);
        GaugeBatTrack.Data = BuildArcGeometry(1.0);
        GaugeCpuTrack.Data = BuildArcGeometry(1.0);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.Telemetry.SnapshotUpdated += OnSnapshotUpdated;
        AppState.Instance.GameWatcher.ActiveGameChanged += OnActiveGameChanged;
        AppState.Instance.TechnicalDetailsChanged += OnTechChanged;
        AppState.Instance.PresentationMode.StateChanged += OnPresentationStateChanged;
        AppState.Instance.ExternalMonitor.StatusChanged += OnExternalMonitorStatusChanged;
        AppState.Instance.ExternalMonitor.LidStateChanged += OnLidStateChanged;
        _subscribedWindow = Window.GetWindow(this) as MainWindow;
        if (_subscribedWindow is not null)
            _subscribedWindow.RightRailVisibilityChanged += OnRightRailVisibilityChanged;

        RefreshStaticChecks();
        if (AppState.Instance.Telemetry.Latest is { } latest)
            UpdateTelemetryUi(latest);
        RedrawSparklines();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.Telemetry.SnapshotUpdated -= OnSnapshotUpdated;
        AppState.Instance.GameWatcher.ActiveGameChanged -= OnActiveGameChanged;
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
        AppState.Instance.PresentationMode.StateChanged -= OnPresentationStateChanged;
        AppState.Instance.ExternalMonitor.StatusChanged -= OnExternalMonitorStatusChanged;
        AppState.Instance.ExternalMonitor.LidStateChanged -= OnLidStateChanged;
        if (_subscribedWindow is not null)
        {
            _subscribedWindow.RightRailVisibilityChanged -= OnRightRailVisibilityChanged;
            _subscribedWindow = null;
        }
        HomeTempSparkCanvas.Children.Clear();
        HomeFanSparkCanvas.Children.Clear();
    }

    private void OnRightRailVisibilityChanged(object? sender, bool _) => RunSafe(RefreshStaticChecks);

    private void OnTechChanged(bool _)
    {
        RunSafe(() =>
        {
            RefreshStaticChecks();
            if (AppState.Instance.Telemetry.Latest is { } latest)
                UpdateTelemetryUi(latest);
        });
    }

    private void OnPresentationStateChanged(bool _) => RunSafe(RefreshStaticChecks);
    private void OnExternalMonitorStatusChanged(string _) => RunSafe(RefreshStaticChecks);
    private void OnLidStateChanged(bool _) => RunSafe(RefreshStaticChecks);

    private void RefreshStaticChecks()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        bool exclusivePref = AppState.Instance.IsExclusiveModeActive;
        int runningAsus = AppState.Instance.AsusServices.CountRunningMyAsusServices();
        int installedAsus = AppState.Instance.AsusServices.CountInstalledMyAsusServices();
        bool exclusive = exclusivePref && (installedAsus == 0 || runningAsus == 0);
        bool isAdmin = AsusServicesManager.IsAdministrator();

        var hw = AppState.Instance.Hardware;
        HeaderTitleText.Text = "Início";
        HeaderSubtitleText.Text = tech ? hw.TechnicalSubtitle : hw.ShortSubtitle;

        if (exclusive)
        {
            BadgeControlText.Text = isAdmin ? "Controle Completo (Admin)" : "Controle Completo (sem Admin)";
            BadgeControlDot.Fill = isAdmin ? BrushGreen : BrushYellow;
        }
        else if (exclusivePref && runningAsus > 0)
        {
            BadgeControlText.Text = $"Controle Parcial ({runningAsus} serviço ASUS ativo)";
            BadgeControlDot.Fill = BrushYellow;
        }
        else
        {
            BadgeControlText.Text = "Modo Seguro";
            BadgeControlDot.Fill = BrushBlue;
        }

        AdminNeededBanner.Visibility = (exclusivePref || AppState.Instance.Config.Current.EnablePawnIoOptional) && !isAdmin
            ? Visibility.Visible
            : Visibility.Collapsed;

        BadgeExternalMonitor.Visibility = AppState.Instance.ExternalMonitor.IsProtectionActive
            ? Visibility.Visible
            : Visibility.Collapsed;

        BadgeLidClosed.Visibility = AppState.Instance.ExternalMonitor.IsLidClosed
            ? Visibility.Visible
            : Visibility.Collapsed;

        bool presActive = AppState.Instance.PresentationMode.IsActive;
        BadgePresentation.Visibility = presActive ? Visibility.Visible : Visibility.Collapsed;
        BtnPresentationMode.Content = presActive ? "Desativar Apresentação" : "Ativar Apresentação";
        BtnPresentationMode.Appearance = presActive ? ControlAppearance.Primary : ControlAppearance.Secondary;
        PresentationDescText.Text = presActive
            ? AppState.Instance.PresentationMode.StatusSummary
            : "Silencia a ventoinha, reduz o consumo em segundo plano e mantém a tela ligada durante apresentações.";

        TempTitleLabel.Text = tech ? "Temperatura interna" : "Temperatura";
        if (AppState.Instance.Telemetry.Latest?.CpuTempC is null)
            TempHintText.Text = "Aguardando leitura";
        var cfg = AppState.Instance.Config.Current;
        CpuBackendText.Text = tech
            ? AppState.Instance.Telemetry.TelemetryBackendSummary
            : (cfg.AdaptiveModeEnabled ? "Modo Adaptativo ativo" : (cfg.EnablePawnIoOptional ? "Ajuste avançado ativo" : "Operação normal"));

        QuickModeTitle.Text = tech
            ? $"Modo da ventoinha (ACPI {AppState.Instance.AtkAcpi.DetectedThermalEndpointLabel})"
            : "Modo da ventoinha";
        QuickModeHint.Text = tech
            ? "Silencioso (1), Equilibrado (0), Desempenho (2)"
            : string.Empty;
        QuickModeHint.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;

        HomeExclusiveTitleText.Text = tech ? "Modo Exclusivo Reversível (MyASUS ↔ VivoWave)" : "Controle Completo";
        if (installedAsus == 0)
        {
            HomePauseAsusBtn.Content = "Controle Completo ativo";
            HomePauseAsusBtn.Appearance = ControlAppearance.Secondary;
            HomeRestoreAsusBtn.Visibility = Visibility.Collapsed;
            HomeExclusiveIcon.Foreground = BrushGreen;
            HomeExclusiveDescText.Text = "Nenhum serviço do MyASUS instalado; controle direto pelo hardware ativo.";
        }
        else if (runningAsus == 0)
        {
            HomePauseAsusBtn.Content = "Controle Completo ativo";
            HomePauseAsusBtn.Appearance = ControlAppearance.Secondary;
            HomeRestoreAsusBtn.Visibility = Visibility.Visible;
            HomeExclusiveIcon.Foreground = BrushGreen;
            HomeExclusiveDescText.Text = AppState.Instance.SessionOnlyExclusiveMode
                ? (tech ? $"Ativo nesta sessão — 0/{installedAsus} serviços MyASUS em execução (touchpad preservado)." : "Ativo apenas nesta sessão (serviços do MyASUS pausados; touchpad preservado).")
                : (tech ? $"Ativo — 0/{installedAsus} serviços MyASUS em execução (touchpad preservado)." : "Ativo — ventoinha e limite de bateria liberados no VivoWave.");
        }
        else if (exclusivePref)
        {
            HomePauseAsusBtn.Content = "Pausar serviços ativos";
            HomePauseAsusBtn.Appearance = ControlAppearance.Primary;
            HomeRestoreAsusBtn.Visibility = Visibility.Visible;
            HomeExclusiveIcon.Foreground = BrushYellow;
            HomeExclusiveDescText.Text = $"Controle Parcial: {runningAsus} de {installedAsus} serviço(s) do MyASUS voltou a rodar em segundo plano.";
        }
        else
        {
            HomePauseAsusBtn.Content = "Ativar Controle Completo";
            HomePauseAsusBtn.Appearance = ControlAppearance.Primary;
            HomeRestoreAsusBtn.Visibility = Visibility.Collapsed;
            HomeExclusiveIcon.Foreground = BrushBlue;
            HomeExclusiveDescText.Text = "Pause os serviços do MyASUS para liberar o controle da ventoinha e o limite da bateria.";
        }

        if (AppState.Instance.ConsumePendingActionMessage() is string pendingMsg && !string.IsNullOrWhiteSpace(pendingMsg))
            ActionStatusText.Text = pendingMsg;

        bool isAcOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        var pState = AppState.Instance.WindowsPower.ReadCurrentState();
        DcOverlayAlertBar.Visibility = (!isAcOnline && pState.DcOverlay == WindowsPowerService.OverlayBestPerformance)
            ? Visibility.Visible
            : Visibility.Collapsed;

        AsusServicesCountText.Text = tech
            ? $"Serviços MyASUS ativos: {runningAsus}/{installedAsus}"
            : string.Empty;
        AsusServicesCountText.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;

        OnActiveGameChanged(AppState.Instance.GameWatcher.ActiveRule);

        bool railOpen = (Window.GetWindow(this) as MainWindow)?.IsRightRailVisible == true;
        HomeFanQuickCard.Visibility = railOpen ? Visibility.Collapsed : Visibility.Visible;
        HomePresentationCard.Visibility = railOpen ? Visibility.Collapsed : Visibility.Visible;
        HomeQuickPresetsCard.Visibility = railOpen ? Visibility.Visible : Visibility.Collapsed;
        HomeProtectionSummaryCard.Visibility = railOpen ? Visibility.Visible : Visibility.Collapsed;

        string activeKey = cfg.ActiveApuPreset ?? "Default";
        HomeActivePresetText.Text = activeKey switch
        {
            "Eco" => "Ativo: Silencioso",
            "Balanced" => "Ativo: Equilibrado",
            "Performance" => "Ativo: Desempenho",
            "Custom" => "Ativo: Personalizado",
            _ => "Ativo: Padrão"
        };
        HomePresetEcoBtn.Appearance = activeKey == "Eco" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        HomePresetBalBtn.Appearance = activeKey == "Balanced" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        HomePresetPerfBtn.Appearance = activeKey == "Performance" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        HomePresetDefBtn.Appearance = activeKey == "Default" ? ControlAppearance.Primary : ControlAppearance.Secondary;

        string batLimitDesc = cfg.OneTimeFullChargeUntilUtc > DateTime.UtcNow
            ? "Carga 100% liberada por 24h"
            : $"Carga limitada em {cfg.BatteryLimitPct}%";
        string monDesc = AppState.Instance.ExternalMonitor.IsProtectionActive
            ? "Monitor externo protegido (tampa fechada)"
            : "Proteção de tampa fechada pronta";
        string gameDesc = cfg.AutoDetectGamesEnabled ? "Detecção de jogos ativa" : "Detecção de jogos manual";
        HomeProtectionLineText.Text = $"{batLimitDesc} • {monDesc} • {gameDesc}";
    }

    private void OnActiveGameChanged(GameProfileRule? rule)
    {
        RunSafe(() =>
        {
            if (rule is null)
            {
                ActiveGameBanner.Visibility = Visibility.Collapsed;
                BadgeGame.Visibility = Visibility.Collapsed;
            }
            else
            {
                ActiveGameMessageText.Text = rule.Name;
                ActiveGameBanner.Visibility = Visibility.Visible;
                BadgeGameText.Text = $"Jogo: {rule.Name}";
                BadgeGame.Visibility = Visibility.Visible;
            }
        });
    }

    private void OnSnapshotUpdated(TelemetrySnapshot snap)
    {
        RunSafe(() =>
        {
            UpdateTelemetryUi(snap);
            RedrawSparklines();
        });
    }

    private void RunSafe(System.Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(action);
    }

    private void UpdateTelemetryUi(TelemetrySnapshot s)
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;

        // Badge energia + dica de bateria somente fora da tomada
        BadgePowerText.Text = s.BatteryPowerOnline ? "Na tomada" : "Na bateria";
        BadgePowerDot.Fill = s.BatteryPowerOnline ? BrushGreen : BrushYellow;
        if (s.BatteryPowerOnline && DcOverlayAlertBar.Visibility == Visibility.Visible)
            DcOverlayAlertBar.Visibility = Visibility.Collapsed;

        // Temperatura + Gauge
        TempText.Text = s.CpuTempC is double t ? $"{t:F1} °C" : "-- °C";
        TempHintText.Text = s.CpuTempC is not double tv
            ? "Sensor indisponível"
            : tech
                ? $"Zona {s.CpuTempSource}"
                : tv switch
                {
                    >= 85 => "Temperatura elevada",
                    >= 75 => "Aquecido",
                    >= 60 => "Moderado",
                    _ => "Frio / Normal"
                };
        if (s.CpuTempC is double tempVal)
        {
            var tempBrush = tempVal switch
            {
                >= 85 => BrushRed,
                >= 75 => BrushOrange,
                >= 60 => BrushGreen,
                _ => BrushBlue
            };
            SetGauge(GaugeTempArc, (tempVal - 25.0) / 75.0, tempBrush);
            TempGaugeIcon.Foreground = tempBrush;
        }

        // Ventoinha CPU + GPU + Gauge
        FanRpmText.Text = s.CpuFanRpm is int r ? $"{r} RPM" : "-- RPM";
        FanModeText.Text = s.AcpiFanMode is int m
            ? (tech ? $"Modo: {AtkAcpiService.FanModeName(m)} ({m})" : $"Modo: {AtkAcpiService.FanModeName(m)}")
            : "Modo: --";
        if (s.GpuFanRpm is int gpuRpm)
        {
            GpuFanHintText.Text = $"2ª ventoinha (GPU): {gpuRpm} RPM";
            GpuFanHintText.Visibility = Visibility.Visible;
        }
        else
        {
            GpuFanHintText.Visibility = Visibility.Collapsed;
        }
        var fanBrush = (s.CpuFanRpm ?? 0) switch
        {
            >= 4200 => BrushHotOrange,
            >= 2800 => BrushOrange,
            _ => BrushBlue
        };
        SetGauge(GaugeFanArc, (s.CpuFanRpm ?? 0) / 5500.0, fanBrush);

        BtnWhisper.Appearance = s.AcpiFanMode == 1 ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnStandard.Appearance = s.AcpiFanMode == 0 ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnPerformance.Appearance = s.AcpiFanMode == 2 ? ControlAppearance.Primary : ControlAppearance.Secondary;

        // Bateria + Gauge
        string powerSrc = s.BatteryPowerOnline ? "Na tomada" : "Na bateria";
        string rate = Math.Abs(s.BatteryRateW) > 0.05 ? $" ({s.BatteryRateW:+0.0;-0.0} W)" : "";
        BatteryPctText.Text = s.BatteryPct is int bp ? $"{bp}%" : "-- %";
        BatteryHealthText.Text = s.BatteryHealthPct is double bh
            ? $"{powerSrc}{rate} • Saúde {bh:F1}% • {s.BatteryCycles?.ToString() ?? "--"} ciclos"
            : $"{powerSrc}{rate}";
        var batBrush = (s.BatteryPct ?? 100) switch
        {
            < 20 => BrushRed,
            <= 40 => BrushOrange,
            _ => BrushGreen
        };
        SetGauge(GaugeBatArc, (s.BatteryPct ?? 0) / 100.0, batBrush);

        // CPU + Gauge
        CpuText.Text = $"{(s.CpuUsagePct is double u ? $"{u:F0}%" : "--")} | {(s.CpuFreqMhz is double f ? $"{f:F0} MHz" : "--")}";
        var cfg = AppState.Instance.Config.Current;
        CpuBackendText.Text = cfg.AdaptiveModeEnabled
            ? "Modo Adaptativo ativo"
            : (cfg.EnablePawnIoOptional ? "Ajuste avançado ativo" : "Operação normal");
        var cpuBrush = (s.CpuUsagePct ?? 0) switch
        {
            >= 90 => BrushRed,
            >= 75 => BrushOrange,
            _ => BrushPurple
        };
        SetGauge(GaugeCpuArc, (s.CpuUsagePct ?? 0) / 100.0, cpuBrush);
    }

    private void RedrawSparklines()
    {
        var history = AppState.Instance.Telemetry.GetHistorySnapshot();
        var recent = history.Count > 30 ? history.GetRange(history.Count - 30, 30) : history;

        var temps = recent.Select(h => h.CpuTempC ?? 0).Where(v => v > 0).ToList();
        DrawMiniSparkline(HomeTempSparkCanvas, temps, 30.0, 95.0, BrushTempOrange, BrushTempFill);

        var fans = recent.Select(h => (double)(h.CpuFanRpm ?? 0)).ToList();
        DrawMiniSparkline(HomeFanSparkCanvas, fans, 0.0, 5500.0, BrushBlue, BrushBlueFill);
    }

    private static void DrawMiniSparkline(Canvas canvas, IReadOnlyList<double> values, double minV, double maxV, SolidColorBrush lineBrush, SolidColorBrush fillBrush)
    {
        canvas.Children.Clear();
        if (values.Count == 0) return;

        double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : 180;
        double h = canvas.ActualHeight > 6 ? canvas.ActualHeight : 28;
        double span = Math.Max(1.0, maxV - minV);

        var line = new Polyline
        {
            Stroke = lineBrush,
            StrokeThickness = 1.8,
            StrokeLineJoin = PenLineJoin.Round
        };
        var area = new Polygon
        {
            Fill = fillBrush
        };

        var pts = values.Count == 1 ? new[] { values[0], values[0] } : values;
        area.Points.Add(new System.Windows.Point(0, h));
        for (int i = 0; i < pts.Count; i++)
        {
            double x = i * (w / Math.Max(1, pts.Count - 1));
            double norm = Math.Clamp((pts[i] - minV) / span, 0.0, 1.0);
            double y = h - norm * (h - 4) - 2;
            var pt = new System.Windows.Point(x, y);
            line.Points.Add(pt);
            area.Points.Add(pt);
        }
        area.Points.Add(new System.Windows.Point(w, h));

        canvas.Children.Add(area);
        canvas.Children.Add(line);
    }

    private static void SetGauge(System.Windows.Shapes.Path arc, double fraction, SolidColorBrush brush)
    {
        arc.Stroke = brush;
        arc.Data = BuildArcGeometry(Math.Clamp(fraction, 0.03, 1.0));
    }

    private static PathGeometry BuildArcGeometry(double fraction)
    {
        const double cx = 22.0;
        const double cy = 22.0;
        const double radius = 17.5;
        const double startDeg = 135.0;
        double sweepDeg = Math.Clamp(fraction, 0.0, 0.999) * 270.0;

        double startRad = startDeg * Math.PI / 180.0;
        double endRad = (startDeg + sweepDeg) * Math.PI / 180.0;

        var startPt = new System.Windows.Point(cx + radius * Math.Cos(startRad), cy + radius * Math.Sin(startRad));
        var endPt = new System.Windows.Point(cx + radius * Math.Cos(endRad), cy + radius * Math.Sin(endRad));

        var fig = new PathFigure { StartPoint = startPt, IsClosed = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = endPt,
            Size = new System.Windows.Size(radius, radius),
            IsLargeArc = sweepDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise
        });

        var geom = new PathGeometry();
        geom.Figures.Add(fig);
        return geom;
    }

    private void FixDcOverlay_Click(object sender, RoutedEventArgs e)
    {
        var res = AppState.Instance.WindowsPower.ApplyOverlayForPowerSource(false, WindowsPowerService.OverlayBalanced);
        ActionStatusText.Text = res.Message;
        RefreshStaticChecks();
    }

    private void SetModeWhisper_Click(object sender, RoutedEventArgs e) => ApplyQuickMode(1);
    private void SetModeStandard_Click(object sender, RoutedEventArgs e) => ApplyQuickMode(0);
    private void SetModePerformance_Click(object sender, RoutedEventArgs e) => ApplyQuickMode(2);

    private void ApplyQuickMode(int mode)
    {
        if (!AppState.Instance.IsExclusiveModeActive)
        {
            ActionStatusText.Text = "Ative o Controle Completo acima para mudar o modo da ventoinha.";
            return;
        }
        var res = AppState.Instance.AtkAcpi.SetFanMode(mode);
        ActionStatusText.Text = res.Message;
        if (AppState.Instance.Telemetry.Latest is { } latest)
            UpdateTelemetryUi(latest);
    }

    private void HomePauseAsus_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ExclusiveModeDialog { Owner = Window.GetWindow(this) };
        dlg.ShowDialog();
        if (dlg.SelectedChoice == ExclusiveModeChoice.Cancel)
            return;

        bool always = dlg.SelectedChoice == ExclusiveModeChoice.Always;
        if (!AsusServicesManager.IsAdministrator())
        {
            if (!AppState.Instance.RequestElevationAndExit(always ? "pause-asus-always" : "pause-asus-once", "Home"))
                ActionStatusText.Text = "Permissão de Administrador cancelada.";
            return;
        }

        var res = AppState.Instance.ActivateExclusiveMode(always);
        ActionStatusText.Text = res.Message;
        RefreshStaticChecks();
        if (Window.GetWindow(this) is MainWindow mw)
            mw.RefreshControlStatusFromChild();
    }

    private void HomeRestoreAsus_Click(object sender, RoutedEventArgs e)
    {
        if (!AsusServicesManager.IsAdministrator())
        {
            if (!AppState.Instance.RequestElevationAndExit("restore-asus", "Home"))
                ActionStatusText.Text = "Permissão de Administrador cancelada.";
            return;
        }

        var res = AppState.Instance.DeactivateExclusiveMode();
        ActionStatusText.Text = res.Message;
        RefreshStaticChecks();
        if (Window.GetWindow(this) is MainWindow mw)
            mw.RefreshControlStatusFromChild();
    }

    private void TogglePresentationMode_Click(object sender, RoutedEventArgs e)
    {
        var res = AppState.Instance.PresentationMode.Toggle();
        ActionStatusText.Text = res.Message;
        RefreshStaticChecks();
    }

    private void ElevateFromHome_Click(object sender, RoutedEventArgs e)
    {
        if (!AppState.Instance.RequestElevationAndExit(null, "Home"))
            ActionStatusText.Text = "Abertura como Administrador cancelada.";
    }

    private void HomePresetEco_Click(object sender, RoutedEventArgs e) => ApplyHomePreset("Eco");
    private void HomePresetBal_Click(object sender, RoutedEventArgs e) => ApplyHomePreset("Balanced");
    private void HomePresetPerf_Click(object sender, RoutedEventArgs e) => ApplyHomePreset("Performance");
    private void HomePresetDef_Click(object sender, RoutedEventArgs e) => ApplyHomePreset("Default");

    private void ApplyHomePreset(string presetKey)
    {
        ActionStatusText.Text = AppState.Instance.ApuTuning.ApplyPreset(presetKey);
        RefreshStaticChecks();
    }

    private void OpenBatteryFromHome_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow mw)
            mw.NavigateTo("Battery");
    }
}
