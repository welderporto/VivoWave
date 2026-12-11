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
    private static SolidColorBrush Freeze(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    private static readonly SolidColorBrush ChartGridFallback = Freeze(35, 148, 163, 184);
    private static readonly SolidColorBrush RpmLineBrush = Freeze(255, 56, 189, 248);
    private static readonly SolidColorBrush TempLineBrush = Freeze(255, 251, 146, 60);

    private bool _loading;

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
        _loading = true;
        var cfg = AppState.Instance.Config.Current;
        int clampedTemp = Math.Clamp(cfg.AlertOverheatTempC, 75, 100);
        AlertTempSlider.Value = clampedTemp;
        AlertTempValueLabel.Text = $"{clampedTemp} °C";
        AlertFanStallToggle.IsChecked = cfg.AlertFanStallEnabled;

        AppState.Instance.Telemetry.SnapshotUpdated += OnSnapshot;
        AppState.Instance.TechnicalDetailsChanged += OnTechChanged;
        ApplyTechText();
        if (AppState.Instance.Telemetry.Latest is { } latest)
            UpdateUi(latest);
        RedrawChart();
        _loading = false;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.Telemetry.SnapshotUpdated -= OnSnapshot;
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
        SparkCanvas.Children.Clear();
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
        bool exclusive = AppState.Instance.IsExclusiveModeActive;
        var hw = AppState.Instance.Hardware;
        string ep = AppState.Instance.AtkAcpi.DetectedThermalEndpointLabel;
        HeaderSubtitleText.Text = tech
            ? $"Leitura via ATKACPI 0x00110013 e perfis térmicos {ep}."
            : "Acompanhe a rotação em tempo real e escolha o perfil da ventoinha.";

        CoolingInfoBanner.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;
        string biosTag = string.IsNullOrWhiteSpace(hw.BiosVersion) ? "" : $" (BIOS {hw.BiosVersion})";
        CoolingInfoTitle.Text = $"Comportamento do Firmware {hw.ShortSubtitle}{biosTag}";
        CoolingInfoMsg.Text = "Em muitos notebooks ASUS Vivobook/Zenbook, a BIOS não expõe curva manual ACPI (0x00110024) nem Full Speed, operando via 3 modos oficiais em ATKACPI. Escrita direta via AsusWinIO64 omitida por segurança.";

        CoolingModeHintText.Text = exclusive
            ? "Alterna entre os 3 modos oficiais da ventoinha (Silencioso, Equilibrado e Desempenho)."
            : "Ative o Controle Completo na tela Início para que o modo escolhido não seja revertido pelo MyASUS.";

        TempTitleLabel.Text = "Temperatura interna";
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
        TempSubHintText.Text = s.CpuTempC is not double tv
            ? "Sensor indisponível"
            : tech
                ? $"Zona ACPI {s.CpuTempSource}"
                : tv switch
                {
                    >= 85 => "Temperatura elevada",
                    >= 75 => "Aquecido",
                    >= 60 => "Moderado",
                    _ => "Frio / Normal"
                };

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
            ?? ChartGridFallback;
        for (int g = 1; g <= 3; g++)
        {
            double gy = g * (h / 4.0);
            SparkCanvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = gy, Y2 = gy, Stroke = gridBrush, StrokeThickness = 1 });
        }

        var rpmLine = new Polyline { Stroke = RpmLineBrush, StrokeThickness = 2.2 };
        var tempLine = new Polyline { Stroke = TempLineBrush, StrokeThickness = 2.2 };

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
            StatusText.Text = "Ative o Controle Completo na tela Início antes de alterar o modo da ventoinha.";
            return;
        }
        StatusText.Text = AppState.Instance.AtkAcpi.SetFanMode(mode).Message;
    }

    private void AlertTempSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int t = (int)Math.Round(e.NewValue);
        if (AlertTempValueLabel is not null)
            AlertTempValueLabel.Text = $"{t} °C";
        if (!IsLoaded || _loading) return;
        PersistAlerts(t, AlertFanStallToggle.IsChecked == true);
    }

    private void SaveAlerts_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        PersistAlerts((int)Math.Round(AlertTempSlider.Value), AlertFanStallToggle.IsChecked == true);
    }

    private void PersistAlerts(int t, bool stall)
    {
        AppState.Instance.Config.Update(c =>
        {
            c.AlertOverheatTempC = t;
            c.AlertFanStallEnabled = stall;
        });
        StatusText.Text = $"Alertas salvos: temperatura ≥ {t} °C | aviso de ventoinha parada = {(stall ? "ativado" : "desativado")}.";
    }
}
