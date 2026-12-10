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
    }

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
        bool exclusive = AppState.Instance.IsExclusiveModeActive;
        bool isAdmin = AsusServicesManager.IsAdministrator();

        var hw = AppState.Instance.Hardware;
        HeaderTitleText.Text = "Início";
        HeaderSubtitleText.Text = tech ? hw.TechnicalSubtitle : hw.ShortSubtitle;

        BadgeControlText.Text = exclusive
            ? (isAdmin ? "Controle Completo (Admin)" : "Controle Completo (sem Admin)")
            : "Modo Seguro";
        BadgeControlDot.Fill = new SolidColorBrush(exclusive
            ? (isAdmin ? System.Windows.Media.Color.FromRgb(74, 222, 128) : System.Windows.Media.Color.FromRgb(251, 191, 36))
            : System.Windows.Media.Color.FromRgb(56, 189, 248));

        AdminNeededBanner.Visibility = (exclusive || AppState.Instance.Config.Current.EnablePawnIoOptional) && !isAdmin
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
            : "Ativa perfil silencioso, aplica EcoQoS em segundo plano e mantém a tela ligada durante apresentações.";

        TempTitleLabel.Text = "Temperatura interna";
        TempHintText.Text = "Sensor térmico";
        CpuBackendText.Text = tech
            ? AppState.Instance.Telemetry.TelemetryBackendSummary
            : "Leitura direta de uso e clock";

        QuickModeTitle.Text = tech
            ? $"Modo da ventoinha (ACPI {AppState.Instance.AtkAcpi.DetectedThermalEndpointLabel})"
            : "Modo da ventoinha";
        QuickModeHint.Text = tech
            ? "Silencioso (1), Equilibrado (0), Desempenho (2)"
            : string.Empty;
        QuickModeHint.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;

        SafeModeBanner.Visibility = exclusive ? Visibility.Collapsed : Visibility.Visible;

        var pState = AppState.Instance.WindowsPower.ReadCurrentState();
        DcOverlayAlertBar.Visibility = pState.DcOverlay == WindowsPowerService.OverlayBestPerformance
            ? Visibility.Visible
            : Visibility.Collapsed;

        int runningAsus = AppState.Instance.AsusServices.CountRunningMyAsusServices();
        int installedAsus = AppState.Instance.AsusServices.CountInstalledMyAsusServices();
        AsusServicesCountText.Text = tech
            ? $"Serviços MyASUS ativos: {runningAsus}/{installedAsus}"
            : string.Empty;
        AsusServicesCountText.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;

        OnActiveGameChanged(AppState.Instance.GameWatcher.ActiveRule);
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

        // Badge energia
        BadgePowerText.Text = s.BatteryPowerOnline ? "Na tomada" : "Na bateria";
        BadgePowerDot.Fill = new SolidColorBrush(s.BatteryPowerOnline
            ? System.Windows.Media.Color.FromRgb(74, 222, 128)
            : System.Windows.Media.Color.FromRgb(251, 191, 36));

        // Temperatura + Gauge
        TempText.Text = s.CpuTempC is double t ? $"{t:F1} °C" : "-- °C";
        TempHintText.Text = s.CpuTempC is null ? "Sensor indisponível" : tech ? $"Zona {s.CpuTempSource}" : "Sensor térmico";
        if (s.CpuTempC is double tempVal)
        {
            var tempColor = tempVal switch
            {
                >= 85 => System.Windows.Media.Color.FromRgb(239, 68, 68),
                >= 75 => System.Windows.Media.Color.FromRgb(245, 158, 11),
                >= 60 => System.Windows.Media.Color.FromRgb(74, 222, 128),
                _ => System.Windows.Media.Color.FromRgb(56, 189, 248)
            };
            SetGauge(GaugeTempArc, (tempVal - 25.0) / 75.0, tempColor);
            TempGaugeIcon.Foreground = new SolidColorBrush(tempColor);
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
        var fanColor = (s.CpuFanRpm ?? 0) switch
        {
            >= 4200 => System.Windows.Media.Color.FromRgb(249, 115, 22),
            >= 2800 => System.Windows.Media.Color.FromRgb(245, 158, 11),
            _ => System.Windows.Media.Color.FromRgb(56, 189, 248)
        };
        SetGauge(GaugeFanArc, (s.CpuFanRpm ?? 0) / 5500.0, fanColor);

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
        var batColor = (s.BatteryPct ?? 100) switch
        {
            < 20 => System.Windows.Media.Color.FromRgb(239, 68, 68),
            <= 40 => System.Windows.Media.Color.FromRgb(245, 158, 11),
            _ => System.Windows.Media.Color.FromRgb(74, 222, 128)
        };
        SetGauge(GaugeBatArc, (s.BatteryPct ?? 0) / 100.0, batColor);

        // CPU + Gauge
        CpuText.Text = $"{(s.CpuUsagePct is double u ? $"{u:F0}%" : "--")} | {(s.CpuFreqMhz is double f ? $"{f:F0} MHz" : "--")}";
        var cpuColor = (s.CpuUsagePct ?? 0) switch
        {
            >= 90 => System.Windows.Media.Color.FromRgb(239, 68, 68),
            >= 75 => System.Windows.Media.Color.FromRgb(245, 158, 11),
            _ => System.Windows.Media.Color.FromRgb(167, 139, 250)
        };
        SetGauge(GaugeCpuArc, (s.CpuUsagePct ?? 0) / 100.0, cpuColor);
    }

    private void RedrawSparklines()
    {
        var history = AppState.Instance.Telemetry.GetHistorySnapshot();
        var recent = history.Count > 30 ? history.GetRange(history.Count - 30, 30) : history;

        var temps = recent.Select(h => h.CpuTempC ?? 0).Where(v => v > 0).ToList();
        DrawMiniSparkline(HomeTempSparkCanvas, temps, 30.0, 95.0, System.Windows.Media.Color.FromRgb(251, 146, 60));

        var fans = recent.Select(h => (double)(h.CpuFanRpm ?? 0)).ToList();
        DrawMiniSparkline(HomeFanSparkCanvas, fans, 0.0, 5500.0, System.Windows.Media.Color.FromRgb(56, 189, 248));
    }

    private static void DrawMiniSparkline(Canvas canvas, IReadOnlyList<double> values, double minV, double maxV, System.Windows.Media.Color color)
    {
        canvas.Children.Clear();
        if (values.Count == 0) return;

        double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : 180;
        double h = canvas.ActualHeight > 6 ? canvas.ActualHeight : 28;
        double span = Math.Max(1.0, maxV - minV);

        var line = new Polyline
        {
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 1.8,
            StrokeLineJoin = PenLineJoin.Round
        };
        var area = new Polygon
        {
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(40, color.R, color.G, color.B))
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

    private static void SetGauge(System.Windows.Shapes.Path arc, double fraction, System.Windows.Media.Color color)
    {
        arc.Stroke = new SolidColorBrush(color);
        arc.Data = BuildArcGeometry(Math.Clamp(fraction, 0.03, 1.0));
    }

    private static PathGeometry BuildArcGeometry(double fraction)
    {
        const double cx = 26.0;
        const double cy = 26.0;
        const double radius = 21.0;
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
            ActionStatusText.Text = "Ative o Controle Completo em Configurações para mudar o modo da ventoinha.";
            return;
        }
        var res = AppState.Instance.AtkAcpi.SetFanMode(mode);
        ActionStatusText.Text = res.Message;
        if (AppState.Instance.Telemetry.Latest is { } latest)
            UpdateTelemetryUi(latest);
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
}
