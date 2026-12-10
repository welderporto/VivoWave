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
        _loading = false;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.Telemetry.SnapshotUpdated -= OnSnapshot;
        AppState.Instance.Telemetry.AlertTriggered -= OnAlert;
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
        AppState.Instance.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(string _) => RunSafe(RedrawAll);
    private void OnTechChanged(bool _) => RunSafe(RedrawAll);
    private void OnSnapshot(TelemetrySnapshot _) => RunSafe(() =>
    {
        CsvToggle.IsChecked = AppState.Instance.Config.Current.CsvLoggingEnabled;
        RedrawAll();
    });
    private void OnAlert(AlertEntry _) => RunSafe(RefreshAlerts);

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
        var hist = AppState.Instance.Telemetry.GetHistorySnapshot();
        bool hasSeries = hist.Count >= 2;
        TempEmptyHint.Visibility = hasSeries ? Visibility.Collapsed : Visibility.Visible;
        RpmEmptyHint.Visibility = hasSeries ? Visibility.Collapsed : Visibility.Visible;
        BatEmptyHint.Visibility = hasSeries ? Visibility.Collapsed : Visibility.Visible;

        if (hist.Count == 0) return;

        bool tech = AppState.Instance.ShowTechnicalDetails;
        var last = hist[^1];
        string temp = last.CpuTempC is double reading ? $"{reading:F1} °C" : "—";
        TempChartLabel.Text = tech && last.CpuTempC is not null
            ? $"Zona ACPI {last.CpuTempSource} · {temp}"
            : $"Temperatura interna · {temp}";
        RpmChartLabel.Text = $"Ventoinha: {(last.CpuFanRpm is int r ? $"{r} RPM" : "--")}";
        BatChartLabel.Text = $"Consumo da Bateria: {last.BatteryRateW:+0.00;-0.00;0.00} W";

        DrawSeries(TempCanvas, hist.Select(x => x.CpuTempC ?? 35).ToList(), 25, 100, System.Windows.Media.Color.FromRgb(251, 146, 60));
        DrawSeries(RpmCanvas, hist.Select(x => (double)(x.CpuFanRpm ?? 0)).ToList(), 0, 6000, System.Windows.Media.Color.FromRgb(56, 189, 248));
        DrawSeries(BatCanvas, hist.Select(x => Math.Abs(x.BatteryRateW)).ToList(), 0, 50, System.Windows.Media.Color.FromRgb(74, 222, 128));
    }

    private static void DrawSeries(Canvas canvas, List<double> values, double minV, double maxV, System.Windows.Media.Color color)
    {
        canvas.Children.Clear();
        if (values.Count < 2) return;
        double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : 700;
        double h = canvas.ActualHeight > 10 ? canvas.ActualHeight : 90;

        var gridBrush = System.Windows.Application.Current?.TryFindResource("VivoChartGridBrush") as System.Windows.Media.Brush
            ?? new SolidColorBrush(System.Windows.Media.Color.FromArgb(35, 148, 163, 184));
        for (int g = 1; g <= 2; g++)
        {
            double gy = g * (h / 3.0);
            canvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = gy, Y2 = gy, Stroke = gridBrush, StrokeThickness = 1 });
        }

        var poly = new Polyline { Stroke = new SolidColorBrush(color), StrokeThickness = 2.2 };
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
