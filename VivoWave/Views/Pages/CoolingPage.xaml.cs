using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using VivoWave.Models;
using VivoWave.Services;
using Wpf.Ui.Controls;

namespace VivoWave.Views.Pages;

public partial class CoolingPage : Page
{
    public CoolingPage()
    {
        InitializeComponent();
        AlertConfirmationText.Text = $"O aviso só aparece se a condição durar pelo menos {TelemetryService.AlertConfirmationSeconds} segundos.";
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SparkCanvas.SizeChanged += (_, _) => RedrawChart();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var cfg = AppState.Instance.Config.Current;
        AlertTempBox.Text = cfg.AlertOverheatTempC.ToString();
        AlertFanStallCheck.IsChecked = cfg.AlertFanStallEnabled;

        AppState.Instance.Telemetry.SnapshotUpdated += OnSnapshot;
        AppState.Instance.TechnicalDetailsChanged += OnTechChanged;
        ApplyTechText();
        if (AppState.Instance.Telemetry.Latest is { } latest)
            UpdateUi(latest);
        RedrawChart();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.Telemetry.SnapshotUpdated -= OnSnapshot;
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
    }

    private void OnTechChanged(bool _)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(() =>
        {
            ApplyTechText();
            if (AppState.Instance.Telemetry.Latest is { } latest)
                UpdateUi(latest);
        });
    }

    private void ApplyTechText()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        var hw = AppState.Instance.Hardware;
        string ep = AppState.Instance.AtkAcpi.DetectedThermalEndpointLabel;
        HeaderSubtitleText.Text = tech
            ? $"Leitura via ATKACPI 0x00110013 e perfis térmicos {ep}."
            : "Acompanhe a rotação em tempo real e escolha o perfil da ventoinha.";

        string biosTag = string.IsNullOrWhiteSpace(hw.BiosVersion) ? "" : $" (BIOS {hw.BiosVersion})";
        CoolingInfoTitle.Text = tech ? $"Comportamento do Firmware {hw.ShortSubtitle}{biosTag}" : "Controle Automático do Firmware";
        CoolingInfoMsg.Text = tech
            ? "Em muitos notebooks ASUS Vivobook/Zenbook, a BIOS não expõe curva manual ACPI (0x00110024) nem Full Speed, operando via 3 modos oficiais em ATKACPI. Escrita direta via AsusWinIO64 omitida por segurança."
            : "Este notebook controla a velocidade da ventoinha automaticamente através de 3 modos oficiais (Silencioso, Equilibrado e Desempenho), garantindo proteção térmica.";

        TempTitleLabel.Text = "Temperatura interna";
        TempSubHintText.Text = "Sensor térmico do notebook";
    }

    private void OnSnapshot(TelemetrySnapshot snap)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() =>
        {
            UpdateUi(snap);
            RedrawChart();
        });
    }

    private void UpdateUi(TelemetrySnapshot s)
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        RpmBigText.Text = s.CpuFanRpm is int r ? $"{r} RPM" : "-- RPM";
        if (s.GpuFanRpm is int gpuRpm)
        {
            GpuFanRpmText.Text = tech
                ? $"2ª ventoinha GPU (0x00110014): {gpuRpm} RPM"
                : $"2ª ventoinha (GPU): {gpuRpm} RPM";
            GpuFanRpmText.Visibility = Visibility.Visible;
        }
        else if (AppState.Instance.AtkAcpi.SupportsGpuFan())
        {
            GpuFanRpmText.Text = "2ª ventoinha (GPU): 0 RPM";
            GpuFanRpmText.Visibility = Visibility.Visible;
        }
        else
        {
            GpuFanRpmText.Visibility = Visibility.Collapsed;
        }
        ModeStatusText.Text = s.AcpiFanMode is int m
            ? (tech ? $"Perfil atual: {AtkAcpiService.FanModeName(m)} ({m})" : $"Perfil atual: {AtkAcpiService.FanModeName(m)}")
            : "Perfil atual: --";
        TempBigText.Text = s.CpuTempC is double t ? $"{t:F1} °C" : "-- °C";
        TempSubHintText.Text = s.CpuTempC is null ? "Sensor indisponível"
            : tech ? $"Zona ACPI {s.CpuTempSource}" : "Sensor térmico do notebook";

        BtnWhisper.Appearance = s.AcpiFanMode == 1 ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnStandard.Appearance = s.AcpiFanMode == 0 ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnPerformance.Appearance = s.AcpiFanMode == 2 ? ControlAppearance.Primary : ControlAppearance.Secondary;
    }

    private void RedrawChart()
    {
        var history = AppState.Instance.Telemetry.GetHistorySnapshot();
        SparkCanvas.Children.Clear();
        if (history.Count < 2)
        {
            ChartEmptyHint.Visibility = Visibility.Visible;
            return;
        }
        ChartEmptyHint.Visibility = Visibility.Collapsed;

        double w = SparkCanvas.ActualWidth > 10 ? SparkCanvas.ActualWidth : 700;
        double h = SparkCanvas.ActualHeight > 10 ? SparkCanvas.ActualHeight : 130;

        var gridBrush = System.Windows.Application.Current?.TryFindResource("VivoChartGridBrush") as System.Windows.Media.Brush
            ?? new SolidColorBrush(System.Windows.Media.Color.FromArgb(35, 148, 163, 184));
        for (int g = 1; g <= 3; g++)
        {
            double gy = g * (h / 4.0);
            SparkCanvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = gy, Y2 = gy, Stroke = gridBrush, StrokeThickness = 1 });
        }

        var rpmLine = new Polyline { Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)), StrokeThickness = 2.2 };
        var tempLine = new Polyline { Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 146, 60)), StrokeThickness = 2.2 };

        for (int i = 0; i < history.Count; i++)
        {
            double x = i * (w / Math.Max(1, history.Count - 1));
            double rpm = history[i].CpuFanRpm ?? 0;
            double temp = history[i].CpuTempC ?? 30;
            double yRpm = h - Math.Clamp(rpm / 6000.0, 0, 1) * (h - 10) - 5;
            double yTemp = h - Math.Clamp((temp - 25.0) / 75.0, 0, 1) * (h - 10) - 5;
            rpmLine.Points.Add(new System.Windows.Point(x, yRpm));
            tempLine.Points.Add(new System.Windows.Point(x, yTemp));
        }

        SparkCanvas.Children.Add(rpmLine);
        SparkCanvas.Children.Add(tempLine);
    }

    private void Whisper_Click(object sender, RoutedEventArgs e) => SetMode(1);
    private void Standard_Click(object sender, RoutedEventArgs e) => SetMode(0);
    private void Performance_Click(object sender, RoutedEventArgs e) => SetMode(2);

    private void SetMode(int mode)
    {
        if (!AppState.Instance.IsExclusiveModeActive)
        {
            StatusText.Text = "Ative o Controle Completo em Configurações antes de alterar o modo da ventoinha.";
            return;
        }
        StatusText.Text = AppState.Instance.AtkAcpi.SetFanMode(mode).Message;
    }

    private void SaveAlerts_Click(object sender, RoutedEventArgs e)
    {
        int t = int.TryParse(AlertTempBox.Text, out int v) ? Math.Clamp(v, 70, 100) : 90;
        AlertTempBox.Text = t.ToString();
        bool stall = AlertFanStallCheck.IsChecked == true;
        AppState.Instance.Config.Update(c =>
        {
            c.AlertOverheatTempC = t;
            c.AlertFanStallEnabled = stall;
        });
        StatusText.Text = $"Alertas salvos: temperatura ≥ {t} °C | aviso de ventoinha parada = {(stall ? "ativado" : "desativado")}.";
    }
}
