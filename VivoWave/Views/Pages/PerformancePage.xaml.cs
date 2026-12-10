using System.Windows;
using System.Windows.Controls;
using VivoWave.Models;
using VivoWave.Services;
using Wpf.Ui.Controls;

namespace VivoWave.Views.Pages;

public partial class PerformancePage : Page
{
    private bool _loading;

    public PerformancePage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.TechnicalDetailsChanged += OnTechChanged;
        LoadState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
    }

    private void OnTechChanged(bool _)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(ApplyTechLabels);
    }

    private void LoadState()
    {
        _loading = true;
        var cfg = AppState.Instance.Config.Current;
        var live = AppState.Instance.WindowsPower.ReadCurrentState();

        AutoAcDcToggle.IsChecked = cfg.AutoAcDcSwitchEnabled;

        SelectByTag(AcAcpiCombo, cfg.AcProfile.AcpiMode.ToString());
        SelectByTag(AcOverlayCombo, live.AcOverlay.ToString("D"));
        SelectByTag(AcBoostCombo, live.AcPerfBoostMode.ToString());
        AcFreqBox.Text = live.AcProcFreqMaxMhz.ToString();
        AcMinPctBox.Text = live.AcProcThrottleMinPct.ToString();

        SelectByTag(DcAcpiCombo, cfg.DcProfile.AcpiMode.ToString());
        SelectByTag(DcOverlayCombo, live.DcOverlay.ToString("D"));
        SelectByTag(DcBoostCombo, live.DcPerfBoostMode.ToString());
        DcFreqBox.Text = live.DcProcFreqMaxMhz.ToString();
        DcMinPctBox.Text = live.DcProcThrottleMinPct.ToString();

        ApplyTechLabels();
        if (AppState.Instance.ConsumePendingActionMessage() is string pendingMsg && !string.IsNullOrWhiteSpace(pendingMsg))
            StatusText.Text = pendingMsg;
        _loading = false;
    }

    private void ApplyTechLabels()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        var hw = AppState.Instance.Hardware;
        string cpuShort = string.IsNullOrWhiteSpace(hw.CpuName) ? "CPU" : hw.CpuName;
        string ep = AppState.Instance.AtkAcpi.DetectedThermalEndpointLabel;
        HeaderTitleText.Text = tech ? $"Desempenho & CPU ({cpuShort})" : "Desempenho & Energia";
        HeaderSubtitleText.Text = tech
            ? $"Controles nativos Windows PPM (HVCI-safe) + Perfis ACPI {ep}."
            : "Configure como o notebook se comporta na tomada e na bateria.";

        UnhidePowerCfgCard.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;
        AcAcpiLabel.Text = tech ? $"Modo Térmico ACPI ({ep}):" : "Modo da Ventoinha:";
        DcAcpiLabel.Text = tech ? $"Modo Térmico ACPI ({ep}):" : "Modo da Ventoinha:";
        AcBoostLabel.Text = tech ? "Modo de Boost (PERFBOOSTMODE):" : "Turbo do Processador:";
        DcBoostLabel.Text = tech ? "Modo de Boost (PERFBOOSTMODE):" : "Turbo do Processador:";
        AcFreqLabel.Text = tech ? "Teto de Frequência (PROCFREQMAX MHz, 0=ilimitado):" : "Limite de Velocidade (MHz, 0=máximo):";
        DcFreqLabel.Text = tech ? "Teto de Frequência (PROCFREQMAX MHz, 0=ilimitado):" : "Limite de Velocidade (MHz, 0=máximo):";

        RefreshGpuModeUi(tech);
    }

    private void RefreshGpuModeUi(bool tech)
    {
        bool hasEco = AppState.Instance.AtkAcpi.SupportsGpuEco();
        bool hasMux = AppState.Instance.AtkAcpi.SupportsGpuMux();
        GpuModeCard.Visibility = (hasEco || hasMux || tech) ? Visibility.Visible : Visibility.Collapsed;
        GpuButtonsPanel.IsEnabled = hasEco || hasMux;
        BtnGpuEco.IsEnabled = hasEco;
        BtnGpuOptimized.IsEnabled = hasEco;
        BtnGpuUltimate.Visibility = hasMux ? Visibility.Visible : Visibility.Collapsed;

        GpuModeTitleText.Text = tech
            ? "Modo da Placa de Vídeo (ATKACPI Eco 0x00090020/120 & MUX)"
            : "Modo da Placa de Vídeo (GPU)";

        if (!hasEco && !hasMux)
        {
            GpuModeDescText.Text = "Este modelo opera apenas com placa gráfica integrada (iGPU) ou não expõe chave GPU via ATKACPI.";
            return;
        }

        string currentPref = AppState.Instance.Config.Current.GpuModePreference ?? "Standard";
        if (hasMux && AppState.Instance.AtkAcpi.GetGpuMuxUltimate() == true)
            currentPref = "Ultimate";
        else if (hasEco && string.Equals(currentPref, "Standard", StringComparison.OrdinalIgnoreCase) &&
                 AppState.Instance.AtkAcpi.GetGpuEcoEnabled() == true)
            currentPref = "Eco";

        GpuModeDescText.Text = "Alterne entre economia máxima (iGPU), modo híbrido (iGPU + dGPU) ou Otimizado automático.";
        BtnGpuEco.Appearance = currentPref == "Eco" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnGpuStandard.Appearance = currentPref == "Standard" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnGpuOptimized.Appearance = currentPref == "Optimized" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnGpuUltimate.Appearance = currentPref == "Ultimate" ? ControlAppearance.Primary : ControlAppearance.Secondary;
    }

    private void GpuMode_Click(object sender, RoutedEventArgs e)
    {
        if (!AppState.Instance.IsExclusiveModeActive)
        {
            StatusText.Text = "Ative o Controle Completo em Configurações para alternar o modo da placa de vídeo.";
            return;
        }

        if (sender is not Wpf.Ui.Controls.Button { Tag: string mode }) return;

        if (mode == "Ultimate")
        {
            var confirm = System.Windows.MessageBox.Show(
                "O modo Ultimate liga o MUX Switch diretamente na GPU dedicada e exige reiniciar o Windows.\n\nDeseja aplicar agora?",
                "VivoWave — Modo Ultimate (MUX)",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);
            if (confirm != System.Windows.MessageBoxResult.Yes) return;
            StatusText.Text = AppState.Instance.AtkAcpi.SetGpuMuxUltimate(true).Message;
            RefreshGpuModeUi(AppState.Instance.ShowTechnicalDetails);
            return;
        }

        if (AppState.Instance.AtkAcpi.GetGpuMuxUltimate() == true)
        {
            var confirmMuxOff = System.Windows.MessageBox.Show(
                "Para sair do modo Ultimate (MUX direto) é necessário reiniciar o notebook.\n\nDeseja voltar ao modo Híbrido agora?",
                "VivoWave — Modo Híbrido",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);
            if (confirmMuxOff == System.Windows.MessageBoxResult.Yes)
                AppState.Instance.AtkAcpi.SetGpuMuxUltimate(false);
        }

        AppState.Instance.Config.Update(c => c.GpuModePreference = mode);
        if (mode == "Eco")
            StatusText.Text = AppState.Instance.AtkAcpi.SetGpuEco(true).Message;
        else if (mode == "Standard")
            StatusText.Text = AppState.Instance.AtkAcpi.SetGpuEco(false).Message;
        else if (mode == "Optimized")
        {
            AppState.Instance.EvaluateOptimizedGpuMode();
            StatusText.Text = "Modo Otimizado ativado (Eco na bateria e GPU Padrão na tomada).";
        }
        RefreshGpuModeUi(AppState.Instance.ShowTechnicalDetails);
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
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void AutoAcDcToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = AutoAcDcToggle.IsChecked == true;
        AppState.Instance.Config.Update(c => c.AutoAcDcSwitchEnabled = on);
        StatusText.Text = $"Alternância automática Tomada ↔ Bateria {(on ? "ativada" : "desativada")}.";
    }

    private void UnhidePowerCfg_Click(object sender, RoutedEventArgs e)
    {
        if (!AsusServicesManager.IsAdministrator())
        {
            if (!AppState.Instance.RequestElevationAndExit("unhide-powercfg", "Performance"))
                StatusText.Text = "Permissao de Administrador cancelada.";
            return;
        }
        var res = AppState.Instance.WindowsPower.UnhideAdvancedPowerSettings();
        StatusText.Text = res.Message;
    }

    private void ApplyAc_Click(object sender, RoutedEventArgs e) => ApplyLine(isAc: true);
    private void ApplyDc_Click(object sender, RoutedEventArgs e) => ApplyLine(isAc: false);

    private void ApplyLine(bool isAc)
    {
        var acpiCombo = isAc ? AcAcpiCombo : DcAcpiCombo;
        var ovCombo = isAc ? AcOverlayCombo : DcOverlayCombo;
        var boostCombo = isAc ? AcBoostCombo : DcBoostCombo;
        var freqBox = isAc ? AcFreqBox : DcFreqBox;
        var minBox = isAc ? AcMinPctBox : DcMinPctBox;

        int acpiMode = int.TryParse((acpiCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int am) ? am : 0;
        string ovStr = (ovCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? Guid.Empty.ToString("D");
        int boost = int.TryParse((boostCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int bm) ? bm : 2;
        int freq = int.TryParse(freqBox.Text, out int fm) ? (fm <= 0 ? 0 : Math.Clamp(fm, 400, 4500)) : 0;
        int minPct = int.TryParse(minBox.Text, out int mp) ? Math.Clamp(mp, 5, 100) : 5;

        freqBox.Text = freq.ToString();
        minBox.Text = minPct.ToString();

        var preset = new PowerProfilePreset
        {
            AcpiMode = acpiMode,
            WindowsOverlayGuid = ovStr,
            PerfBoostMode = boost,
            ProcFreqMaxMhz = freq,
            ProcThrottleMinPct = minPct
        };

        AppState.Instance.Config.Update(c =>
        {
            if (isAc) c.AcProfile = preset;
            else c.DcProfile = preset;
        });

        var msgs = new List<string>();
        if (Guid.TryParse(ovStr, out var ovGuid))
            msgs.Add(AppState.Instance.WindowsPower.ApplyOverlayForPowerSource(isAc, ovGuid).Message);
        msgs.Add(AppState.Instance.WindowsPower.ApplyProcessorSettings(isAc, boost, freq, minPct).Message);

        bool currentlyAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        if (currentlyAc == isAc && AppState.Instance.IsExclusiveModeActive)
            msgs.Add(AppState.Instance.AtkAcpi.SetFanMode(acpiMode).Message);
        else if (currentlyAc == isAc)
            msgs.Add("Ventoinha mantida (ative Controle Completo em Configurações para alterá-la).");

        StatusText.Text = string.Join(" | ", msgs);
    }
}
