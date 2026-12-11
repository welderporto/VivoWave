using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using VivoWave.Models;
using VivoWave.Services;

namespace VivoWave.Views.Pages;

public partial class HistoryPage : Page
{
    private static SolidColorBrush Freeze(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    private static readonly SolidColorBrush ChartGridFallback = Freeze(35, 148, 163, 184);
    private static readonly SolidColorBrush BatBrush = Freeze(255, 74, 222, 128);
    private static readonly SolidColorBrush TempBrush = Freeze(255, 251, 146, 60);
    private static readonly SolidColorBrush RpmBrush = Freeze(255, 56, 189, 248);

    private bool _loading;

    public HistoryPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        TempCanvas.SizeChanged += (_, _) => RedrawAll();
        RpmCanvas.SizeChanged += (_, _) => RedrawAll();
        BatCanvas.SizeChanged += (_, _) => RedrawAll();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loading = true;
        CsvToggle.IsChecked = AppState.Instance.Config.Current.CsvLoggingEnabled;
        CsvPathText.Text = AppState.Instance.Telemetry.LogDirectory;
        AppState.Instance.Telemetry.SnapshotUpdated += OnSnapshot;
        AppState.Instance.Telemetry.AlertTriggered += OnAlert;
        AppState.Instance.TechnicalDetailsChanged += OnTechChanged;
        AppState.Instance.ThemeChanged += OnThemeChanged;
        RedrawAll();
        RefreshAlerts();
        ApplyStabilityTechText();
        _loading = false;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.Telemetry.SnapshotUpdated -= OnSnapshot;
        AppState.Instance.Telemetry.AlertTriggered -= OnAlert;
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
        AppState.Instance.ThemeChanged -= OnThemeChanged;
        TempCanvas.Children.Clear();
        RpmCanvas.Children.Clear();
        BatCanvas.Children.Clear();
        AlertsList.ItemsSource = null;
        InstabilityEntriesList.ItemsSource = null;
    }

    private void OnThemeChanged(string _) => RunSafe(RedrawAll);
    private void OnTechChanged(bool _) => RunSafe(() =>
    {
        ApplyStabilityTechText();
        RedrawAll();
    });
    private void OnSnapshot(TelemetrySnapshot _) => RunSafe(() =>
    {
        CsvToggle.IsChecked = AppState.Instance.Config.Current.CsvLoggingEnabled;
        RedrawAll();
    });
    private void OnAlert(AlertEntry _) => RunSafe(RefreshAlerts);

    private void ApplyStabilityTechText()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        StabilityTitleText.Text = tech
            ? "Monitor de Estabilidade do Hardware (AutoOC.dll / Event Log)"
            : "Verificação de Estabilidade do Sistema";
        StabilitySubtitleText.Text = tech
            ? "Verifica eventos WHEA, TDR da GPU AMD (amdkmdag), Kernel-Power 41 e Bugcheck 1001 sem usar drivers."
            : "Verifica se o Windows registrou travamentos de vídeo ou reinicializações inesperadas nos últimos 3 dias.";
    }

    private void ScanInstability_Click(object sender, RoutedEventArgs e)
    {
        var report = AppState.Instance.ApuTuning.ScanRecentInstabilityEvents(72);
        InstabilitySummaryText.Text = report.Summary;
        InstabilityEntriesList.ItemsSource = report.RecentEntries;
    }

    private void RunSafe(System.Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(action);
    }

    private void RefreshAlerts()
    {
        var alerts = AppState.Instance.Telemetry.GetAlertsSnapshot();
        bool has = alerts.Count > 0;
        NoAlertsBox.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        AlertsList.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        AlertsList.ItemsSource = null;
        AlertsList.ItemsSource = alerts;
    }

    private void RedrawAll()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        CsvPathText.Text = tech
            ? AppState.Instance.Telemetry.LogDirectory
            : "Salva automaticamente os registros de temperatura e ventoinha em planilha.";

        var hist = AppState.Instance.Telemetry.GetHistorySnapshot();
        bool hasSeries = hist.Count >= 2;
        TempEmptyHint.Visibility = hasSeries ? Visibility.Collapsed : Visibility.Visible;
        RpmEmptyHint.Visibility = hasSeries ? Visibility.Collapsed : Visibility.Visible;
        BatEmptyHint.Visibility = hasSeries ? Visibility.Collapsed : Visibility.Visible;

        if (hist.Count == 0) return;

        var last = hist[^1];
        var validTemps = hist.Where(x => x.CpuTempC.HasValue).Select(x => x.CpuTempC!.Value).ToList();
        string tempMinMax = validTemps.Count > 1
            ? $" (mín {validTemps.Min():F0} °C · máx {validTemps.Max():F0} °C)"
            : "";
        string temp = last.CpuTempC is double reading ? $"{reading:F1} °C" : "—";
        TempChartLabel.Text = tech && last.CpuTempC is not null
            ? $"Zona ACPI {last.CpuTempSource} · {temp}{tempMinMax}"
            : $"Temperatura interna · {temp}{tempMinMax}";

        var validRpm = hist.Where(x => x.CpuFanRpm.HasValue).Select(x => x.CpuFanRpm!.Value).ToList();
        string rpmMinMax = validRpm.Count > 1 ? $" (mín {validRpm.Min()} · máx {validRpm.Max()} RPM)" : "";
        RpmChartLabel.Text = $"Ventoinha: {(last.CpuFanRpm is int r ? $"{r} RPM" : "--")}{rpmMinMax}";

        bool hasBatActivity = hist.Any(x => Math.Abs(x.BatteryRateW) >= 0.15);
        if (!tech && last.BatteryPowerOnline && !hasBatActivity)
        {
            BatCanvasGrid.Visibility = Visibility.Collapsed;
            BatChartLabel.Text = "Consumo da Bateria: Na tomada (0,00 W)";
        }
        else
        {
            BatCanvasGrid.Visibility = Visibility.Visible;
            BatChartLabel.Text = $"Consumo da Bateria: {last.BatteryRateW:+0.00;-0.00;0.00} W";
            DrawSeries(BatCanvas, hist.Select(x => Math.Abs(x.BatteryRateW)).ToList(), 0, 50, BatBrush);
        }

        DrawSeries(TempCanvas, hist.Select(x => x.CpuTempC ?? 35).ToList(), 25, 100, TempBrush);
        DrawSeries(RpmCanvas, hist.Select(x => (double)(x.CpuFanRpm ?? 0)).ToList(), 0, 6000, RpmBrush);
    }

    private static void DrawSeries(Canvas canvas, List<double> values, double minV, double maxV, SolidColorBrush lineBrush)
    {
        canvas.Children.Clear();
        if (values.Count < 2) return;
        double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : 700;
        double h = canvas.ActualHeight > 10 ? canvas.ActualHeight : 90;

        var gridBrush = System.Windows.Application.Current?.TryFindResource("VivoChartGridBrush") as System.Windows.Media.Brush
            ?? ChartGridFallback;
        for (int g = 1; g <= 2; g++)
        {
            double gy = g * (h / 3.0);
            canvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = gy, Y2 = gy, Stroke = gridBrush, StrokeThickness = 1 });
        }

        var poly = new Polyline { Stroke = lineBrush, StrokeThickness = 2.2 };
        for (int i = 0; i < values.Count; i++)
        {
            double x = i * (w / Math.Max(1, values.Count - 1));
            double norm = Math.Clamp((values[i] - minV) / Math.Max(1, maxV - minV), 0, 1);
            double y = h - norm * (h - 8) - 4;
            poly.Points.Add(new System.Windows.Point(x, y));
        }
        canvas.Children.Add(poly);
    }

    private void CsvToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = CsvToggle.IsChecked == true;
        AppState.Instance.Config.Update(c => c.CsvLoggingEnabled = on);
    }

    private void OpenLogsFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppState.Instance.Telemetry.LogDirectory);
        Process.Start(new ProcessStartInfo
        {
            FileName = AppState.Instance.Telemetry.LogDirectory,
            UseShellExecute = true
        });
    }
}
