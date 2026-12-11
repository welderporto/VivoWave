using System.Windows;
using System.Windows.Input;
using VivoWave.Models;
using VivoWave.Services;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;

namespace VivoWave.Views;

public partial class TrayHub : System.Windows.Controls.UserControl
{
    private readonly ConfigService _config;

    public event System.Action? OpenRequested;
    public event System.Action? ExitRequested;
    public event System.Action? CloseRequested;
    public event System.Action<string>? NavigateRequested;
    public event Func<int, (bool Success, string Message)>? FanRequested;
    public event Func<int, (bool Success, string Message)>? BatteryRequested;
    public event Func<(bool Success, string Message)>? PresentationRequested;
    public event Func<(bool Success, string Message)>? OverlayRequested;

    public TrayHub(ConfigService config)
    {
        _config = config;
        InitializeComponent();
        BrandTitleText.Text = $"VivoWave {UpdateCheckService.GetCurrentVersion()}";
        Refresh(null);
    }

    public void FocusCloseButton()
    {
        StatusText.Visibility = Visibility.Collapsed;
        CloseButton.Focus();
    }

    public void Refresh(TelemetrySnapshot? snapshot)
    {
        TemperatureText.Text = snapshot?.CpuTempC is double temp ? $"{temp:F1} °C" : "— °C";
        FanText.Text = snapshot?.CpuFanRpm is int rpm ? $"{rpm} RPM" : "— RPM";
        BatteryText.Text = snapshot?.BatteryPct is int battery ? $"{battery}%" : "— %";
        SourceText.Text = snapshot is null ? "Energia indisponível" : snapshot.BatteryPowerOnline ? "Na tomada" : "Na bateria";
        SetFanHighlight(snapshot?.AcpiFanMode);
        RefreshControls();
    }

    private void RefreshControls()
    {
        var config = _config.Current;
        bool exclusive = AppState.Instance.IsExclusiveModeActive;
        FanButtons.IsEnabled = ChargeButtons.IsEnabled = exclusive;
        ControlHint.Visibility = exclusive ? Visibility.Collapsed : Visibility.Visible;
        bool fullCharge = config.BatteryLimitPct == 100 || config.OneTimeFullChargeUntilUtc > DateTime.UtcNow;
        Charge80Button.Appearance = Highlight(!fullCharge && config.BatteryLimitPct == 80);
        Charge100Button.Appearance = Highlight(fullCharge);
        bool pres = AppState.Instance.PresentationMode.IsActive;
        PresentationButton.Appearance = Highlight(pres);
        PresentationButton.Content = pres ? "Desativar Apresentação" : "Apresentação";
        bool ov = _config.Current.OverlayEnabled;
        OverlayButton.Appearance = Highlight(ov);
        OverlayButton.Content = ov ? "Overlay Ativo" : "Overlay FPS";
        CsvButton.Content = config.CsvLoggingEnabled ? "Parar gravação CSV" : "Gravar CSV";
    }

    private void SetFanHighlight(int? mode)
    {
        QuietButton.Appearance = Highlight(mode == 1);
        BalancedButton.Appearance = Highlight(mode == 0);
        PerformanceButton.Appearance = Highlight(mode == 2);
    }

    private static ControlAppearance Highlight(bool selected) => selected ? ControlAppearance.Primary : ControlAppearance.Secondary;

    private void Fan_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string value } && int.TryParse(value, out int mode) && FanRequested?.Invoke(mode) is { } result)
        {
            if (result.Success) SetFanHighlight(mode);
            ShowStatus(result.Success ? AtkAcpiService.FanModeName(mode) : result.Message);
        }
    }

    private void Battery_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string value } && int.TryParse(value, out int limit) && BatteryRequested?.Invoke(limit) is { } result)
        {
            RefreshControls();
            ShowStatus(result.Success ? $"Limite definido em {limit}%." : result.Message);
        }
    }

    private void Csv_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = !_config.Current.CsvLoggingEnabled;
        try
        {
            _config.Update(c => c.CsvLoggingEnabled = enabled);
            ShowStatus(enabled ? "Gravação iniciada." : "Gravação encerrada.");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _config.Current.CsvLoggingEnabled = !enabled;
            ShowStatus("Não foi possível salvar a configuração do histórico.");
        }
        RefreshControls();
    }

    private void Presentation_Click(object sender, RoutedEventArgs e)
    {
        if (PresentationRequested?.Invoke() is { } res)
        {
            RefreshControls();
            ShowStatus(res.Message);
        }
    }

    private void Overlay_Click(object sender, RoutedEventArgs e)
    {
        if (OverlayRequested?.Invoke() is { } res)
        {
            RefreshControls();
            ShowStatus(res.Message);
        }
    }

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
    }

    private void Open_Click(object sender, RoutedEventArgs e) => OpenRequested?.Invoke();
    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
    private void Exit_Click(object sender, RoutedEventArgs e) => ExitRequested?.Invoke();
    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page }) NavigateRequested?.Invoke(page);
    }

    private void Hub_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        CloseRequested?.Invoke();
    }
}
