using System.Windows;
using System.Windows.Controls;
using VivoWave.Services;

namespace VivoWave.Views.Pages;

public partial class PeripheralsPage : Page
{
    private AsusPeripheralDevice? _mouse;
    private AsusPeripheralDevice? _keyboard;
    private AsusPeripheralDevice? _headset;

    public PeripheralsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.AsusPeripherals.PeripheralsChanged += OnPeripheralsChanged;
        AppState.Instance.TechnicalDetailsChanged += OnTechChanged;
        RefreshUi();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.AsusPeripherals.PeripheralsChanged -= OnPeripheralsChanged;
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
    }

    private void OnPeripheralsChanged()
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(RefreshUi);
    }

    private void OnTechChanged(bool _)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(RefreshUi);
    }

    private void RefreshUi()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        var svc = AppState.Instance.AsusPeripherals;
        var list = svc.GetSnapshot();

        HeaderSubtitleText.Text = tech
            ? "Comunicação direta via HidSharp (VID 0x0B05, Usage Page 0xFF00, receptor ROG OMNI 0x1ACE e Aura Laptop HID 0x5D)."
            : "Configure mouses, teclados, headsets ASUS compatíveis e iluminação do notebook conectados via USB ou receptor sem fio.";

        bool auraSupported = svc.SupportsLaptopAura;
        LaptopAuraCard.Visibility = (auraSupported || tech) ? Visibility.Visible : Visibility.Collapsed;
        LaptopAuraControlsGrid.IsEnabled = auraSupported;
        LaptopAuraHintText.Text = auraSupported
            ? "Controlador Aura RGB do notebook detectado. Escolha efeito, velocidade e cor."
            : "Este modelo de notebook não expõe controlador Aura RGB interno via USB HID (0x5D).";

        _mouse = list.FirstOrDefault(d => d.Kind == PeripheralKind.Mouse);
        _keyboard = list.FirstOrDefault(d => d.Kind == PeripheralKind.Keyboard);
        _headset = list.FirstOrDefault(d => d.Kind == PeripheralKind.Headset);

        bool any = _mouse is not null || _keyboard is not null || _headset is not null;
        EmptyPeripheralsCard.Visibility = any ? Visibility.Collapsed : Visibility.Visible;

        MouseCard.Visibility = _mouse is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_mouse is not null)
        {
            MouseNameText.Text = _mouse.Name;
            MouseSubText.Text = _mouse.IsOmni
                ? "Conectado via receptor sem fio ROG OMNI"
                : $"USB HID PID 0x{_mouse.ProductId:X4}";
            MouseBatteryBadge.Text = _mouse.BatteryPct >= 0
                ? $"Bateria: {_mouse.BatteryPct}%{(_mouse.Charging ? " (Carregando)" : "")}"
                : "USB com fio";
            MouseDpiSlider.Value = Math.Clamp(_mouse.CurrentDpi, 200, 16000);
            MouseDpiValueText.Text = _mouse.CurrentDpi.ToString();
            SelectByTag(MousePollingCombo, _mouse.PollingRateIndex.ToString());
            MouseAngleCheck.IsChecked = _mouse.AngleSnapping;
        }

        KeyboardCard.Visibility = _keyboard is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_keyboard is not null)
        {
            KeyboardNameText.Text = _keyboard.Name;
            KeyboardSubText.Text = _keyboard.IsOmni
                ? "Conectado via receptor sem fio ROG OMNI"
                : $"USB HID PID 0x{_keyboard.ProductId:X4}";
            KeyboardBatteryBadge.Text = _keyboard.BatteryPct >= 0
                ? $"Bateria: {_keyboard.BatteryPct}%{(_keyboard.Charging ? " (Carregando)" : "")}"
                : "USB com fio";
        }

        HeadsetCard.Visibility = _headset is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_headset is not null)
        {
            HeadsetNameText.Text = _headset.Name;
            HeadsetSubText.Text = $"USB HID PID 0x{_headset.ProductId:X4}";
            HeadsetBatteryBadge.Text = _headset.BatteryPct >= 0
                ? $"Bateria: {_headset.BatteryPct}%{(_headset.Charging ? " (Carregando)" : "")}"
                : "Conectado";
            HsEqCheck.IsChecked = _headset.EqualizerEnabled;
            HsSidetoneCheck.IsChecked = _headset.SidetoneEnabled;
            HsSidetoneSlider.Value = _headset.SidetoneLevel;
            HsNrCheck.IsChecked = _headset.NoiseReductionEnabled;
            SelectByTag(HsNrLevelCombo, _headset.NoiseReductionLevel.ToString());
            SelectByTag(HsAncCombo, _headset.AncMode.ToString());
        }
    }

    private void Rescan_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "Procurando dispositivos ASUS conectados na porta USB...";
        Task.Run(() =>
        {
            AppState.Instance.AsusPeripherals.ScanNow();
            Dispatcher.BeginInvoke(() =>
            {
                RefreshUi();
                int count = AppState.Instance.AsusPeripherals.DeviceCount;
                StatusText.Text = count > 0
                    ? $"Varredura concluída: {count} periférico(s) ASUS encontrado(s)."
                    : "Varredura concluída: nenhum mouse, teclado ou headset USB ASUS encontrado.";
            });
        });
    }

    private void ApplyLaptopAura_Click(object sender, RoutedEventArgs e)
    {
        int mode = int.TryParse((LaptopAuraModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int m) ? m : 0;
        int speed = int.TryParse((LaptopAuraSpeedCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int s) ? s : 1;
        var (r, g, b) = ParseHexColor((LaptopAuraColorCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString());
        StatusText.Text = AppState.Instance.AsusPeripherals.ApplyLaptopAura(mode, speed, r, g, b).Message;
    }

    private void MouseDpiSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || MouseDpiValueText is null) return;
        MouseDpiValueText.Text = ((int)Math.Round(e.NewValue)).ToString();
    }

    private void ApplyMouse_Click(object sender, RoutedEventArgs e)
    {
        if (_mouse is null) return;
        int stage = int.TryParse((MouseDpiStageCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int st) ? st : 1;
        int dpi = (int)Math.Round(MouseDpiSlider.Value);
        int polling = int.TryParse((MousePollingCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int p) ? p : 3;
        int lod = int.TryParse((MouseLodCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int l) ? l : 0;
        bool angle = MouseAngleCheck.IsChecked == true;
        int lightMode = int.TryParse((MouseLightCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int lm) ? lm : 0;
        int br = (int)Math.Round(MouseBrightnessSlider.Value);
        var (r, g, b) = ParseHexColor((MouseColorCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString());

        var res = AppState.Instance.AsusPeripherals.ApplyMouseSettings(
            _mouse, dpi, stage, polling, lod, angle, lightMode, br, r, g, b);
        StatusText.Text = res.Message;
    }

    private void ApplyKeyboard_Click(object sender, RoutedEventArgs e)
    {
        if (_keyboard is null) return;
        int mode = int.TryParse((KbModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int m) ? m : 0;
        int speed = int.TryParse((KbSpeedCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int s) ? s : 1;
        int br = (int)Math.Round(KbBrightnessSlider.Value);
        var (r, g, b) = ParseHexColor((KbColorCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString());

        var res = AppState.Instance.AsusPeripherals.ApplyKeyboardLighting(_keyboard, mode, br, speed, r, g, b);
        StatusText.Text = res.Message;
    }

    private void ApplyHeadset_Click(object sender, RoutedEventArgs e)
    {
        if (_headset is null) return;
        int lightMode = int.TryParse((HsLightModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int lm) ? lm : 1;
        var (r, g, b) = ParseHexColor((HsColorCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString());
        bool eqOn = HsEqCheck.IsChecked == true;
        string preset = (HsEqPresetCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Default (Neutro)";
        bool stOn = HsSidetoneCheck.IsChecked == true;
        int stLvl = (int)Math.Round(HsSidetoneSlider.Value);
        bool nrOn = HsNrCheck.IsChecked == true;
        int nrLvl = int.TryParse((HsNrLevelCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int nrl) ? nrl : 1;
        int anc = int.TryParse((HsAncCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int a) ? a : 0;

        var res = AppState.Instance.AsusPeripherals.ApplyHeadsetSettings(
            _headset, lightMode, 100, r, g, b, eqOn, preset, stOn, stLvl, nrOn, nrLvl, anc);
        StatusText.Text = res.Message;
    }

    private static void SelectByTag(System.Windows.Controls.ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    private static (byte R, byte G, byte B) ParseHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || !hex.StartsWith('#') || hex.Length != 7)
            return (14, 165, 233);
        try
        {
            byte r = Convert.ToByte(hex.Substring(1, 2), 16);
            byte g = Convert.ToByte(hex.Substring(3, 2), 16);
            byte b = Convert.ToByte(hex.Substring(5, 2), 16);
            return (r, g, b);
        }
        catch
        {
            return (14, 165, 233);
        }
    }
}
