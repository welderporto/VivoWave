using System.Windows;
using System.Windows.Controls;
using VivoWave.Services;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;

namespace VivoWave.Views.Pages;

public partial class DisplayInputPage : Page
{
    private bool _loading = true;

    public DisplayInputPage()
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
            Dispatcher.BeginInvoke(ApplyTechText);
    }

    private void LoadState()
    {
        _loading = true;
        var cfg = AppState.Instance.Config.Current;
        FnLockToggle.IsChecked = cfg.FnLockEnabled;
        FnLockInvertedCheck.IsChecked = cfg.FnLockInverted;
        FnF12CustomBox.Text = cfg.FnF12CustomCommand;

        foreach (ComboBoxItem item in FnF12ActionCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), cfg.FnF12Action, StringComparison.OrdinalIgnoreCase))
            {
                FnF12ActionCombo.SelectedItem = item;
                break;
            }
        }
        if (FnF12ActionCombo.SelectedIndex < 0) FnF12ActionCombo.SelectedIndex = 0;

        PopulateRefreshRates(cfg);
        DimmingSlider.Value = Math.Clamp(cfg.FlickerFreeDimmingPct, 50, 100);
        DimmingPercentText.Text = $"{(int)DimmingSlider.Value}%";
        RefreshKeyboardBacklightUi();
        RefreshExtraPanelToggles();
        ApplyTechText();
        UpdateFnF12CustomVisibility();
        _loading = false;
    }

    private void RefreshExtraPanelToggles()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        bool odSupported = AppState.Instance.AtkAcpi.SupportsPanelOverdrive();
        PanelOverdriveCard.Visibility = (odSupported || tech) ? Visibility.Visible : Visibility.Collapsed;
        PanelOverdriveToggle.IsEnabled = odSupported;
        PanelOverdriveTitleText.Text = tech ? "Overdrive do Painel (0x00050019)" : "Overdrive do Painel (Tempo de Resposta)";
        if (odSupported)
        {
            PanelOverdriveToggle.IsChecked = AppState.Instance.AtkAcpi.GetPanelOverdrive() ?? AppState.Instance.Config.Current.PanelOverdriveEnabled;
            PanelOverdriveDescText.Text = "Reduz rastro em jogos em painéis com suporte a Overdrive.";
        }
        else
        {
            PanelOverdriveDescText.Text = "Este modelo de painel não expõe controle de Overdrive via ATKACPI.";
        }

        bool bootSupported = AppState.Instance.AtkAcpi.SupportsBootSound();
        BootSoundCard.Visibility = (bootSupported || tech) ? Visibility.Visible : Visibility.Collapsed;
        BootSoundToggle.IsEnabled = bootSupported;
        BootSoundTitleText.Text = tech ? "Som de Inicialização ASUS (0x00130022)" : "Som de Inicialização ASUS (Boot Sound)";
        if (bootSupported)
        {
            BootSoundToggle.IsChecked = AppState.Instance.AtkAcpi.GetBootSound() ?? AppState.Instance.Config.Current.BootSoundEnabled ?? false;
            BootSoundDescText.Text = "Ativa ou silencia o som emitido pelo notebook ao ligar na tela da ASUS.";
        }
        else
        {
            BootSoundDescText.Text = "Este modelo não expõe controle do som de boot via ATKACPI.";
        }
    }

    private void PopulateRefreshRates(VivoWave.Models.AppConfig cfg)
    {
        AutoRefreshToggle.IsChecked = cfg.AutoRefreshRateEnabled;
        var info = DisplayRefreshService.GetCurrentDisplayInfo();

        AcRefreshCombo.Items.Clear();
        DcRefreshCombo.Items.Clear();

        AcRefreshCombo.Items.Add(new ComboBoxItem { Content = $"Máxima ({info.SupportedRates.Max()} Hz)", Tag = 0 });
        foreach (int hz in info.SupportedRates)
        {
            AcRefreshCombo.Items.Add(new ComboBoxItem { Content = $"{hz} Hz", Tag = hz });
            DcRefreshCombo.Items.Add(new ComboBoxItem { Content = $"{hz} Hz", Tag = hz });
        }

        SelectRefreshItem(AcRefreshCombo, cfg.AcRefreshRateHz);
        int dcTarget = cfg.DcRefreshRateHz > 0 && info.SupportedRates.Contains(cfg.DcRefreshRateHz)
            ? cfg.DcRefreshRateHz
            : info.SupportedRates.Min();
        SelectRefreshItem(DcRefreshCombo, dcTarget);
    }

    private static void SelectRefreshItem(System.Windows.Controls.ComboBox combo, int tagValue)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (item.Tag is int t && t == tagValue)
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void RefreshKeyboardBacklightUi()
    {
        bool supported = AppState.Instance.AtkAcpi.SupportsKeyboardBacklight();
        bool tech = AppState.Instance.ShowTechnicalDetails;
        KbdBacklightCard.Visibility = (supported || tech) ? Visibility.Visible : Visibility.Collapsed;
        KbdBacklightButtonsPanel.IsEnabled = supported;

        if (!supported)
        {
            KbdBacklightHintText.Text = "Firmware deste modelo não expõe LED de teclado em ATKACPI (0x00050021).";
            return;
        }

        int current = AppState.Instance.AtkAcpi.GetKeyboardBacklightLevel()
            ?? AppState.Instance.Config.Current.KeyboardBacklightLevel;
        KbdBacklightHintText.Text = tech
            ? "Escolha o nível da luz de fundo do teclado (0x00050021)."
            : "Escolha o nível de iluminação das teclas.";
        HighlightKbdButton(current);
    }

    private void HighlightKbdButton(int level)
    {
        BtnKbd0.Appearance = level == 0 ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnKbd1.Appearance = level == 1 ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnKbd2.Appearance = level == 2 ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnKbd3.Appearance = level == 3 ? ControlAppearance.Primary : ControlAppearance.Secondary;
    }

    private void ApplyTechText()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        var icms = AppState.Instance.SplendidAndHotkeys.ListInstalledIcmProfiles();
        var exe = AppState.Instance.SplendidAndHotkeys.FindAsusSplendidExe();
        var disp = DisplayRefreshService.GetCurrentDisplayInfo();

        HeaderTitleText.Text = tech ? "Tela (Splendid & Hz) & Teclado (ATKACPI)" : "Tela & Teclado";
        HeaderSubtitleText.Text = tech
            ? "Perfis Splendid (.icm), taxa de atualização Win32, teclado retroiluminado (0x00050021), Fn-Lock (0x00100023) e Fn+F12."
            : "Perfis de cor da tela, brilho noturno, trava das teclas F1–F12, luz do microfone e atalho Fn+F12.";

        SplendidTitleText.Text = tech ? "Perfil de Cor Splendid (AsusSplendid.exe)" : "Modo de Cor da Tela";
        IcmInfoText.Text = exe is not null
            ? (tech ? $"Perfis detectados: {string.Join(", ", icms)}" : "Escolha o ajuste visual que preferir.")
            : "Recurso Splendid da ASUS não encontrado neste sistema.";

        bool multiHz = disp.SupportedRates.Count > 1;
        RefreshTitleText.Text = tech
            ? "Taxa de Atualização Automática (ChangeDisplaySettingsExW)"
            : (multiHz ? "Taxa de Atualização Automática da Tela (Hz)" : "Taxa de Atualização da Tela");
        RefreshInfoText.Text = multiHz
            ? $"Resolução {disp.Width}×{disp.Height} @ {disp.CurrentHz} Hz · Taxas suportadas: {string.Join(", ", disp.SupportedRates)} Hz."
            : (tech
                ? $"Painel {disp.Width}×{disp.Height} @ {disp.CurrentHz} Hz (taxa única disponível)."
                : $"Painel {disp.Width}×{disp.Height} operando em {disp.CurrentHz} Hz (taxa única disponível nesta tela).");

        var refreshControlsVis = (multiHz || tech) ? Visibility.Visible : Visibility.Collapsed;
        AutoRefreshToggle.Visibility = refreshControlsVis;
        RefreshRatesRowGrid.Visibility = refreshControlsVis;
        RefreshHeaderGrid.Margin = refreshControlsVis == Visibility.Visible ? new Thickness(0, 0, 0, 10) : new Thickness(0);

        KbdBacklightTitleText.Text = tech
            ? "Brilho do Teclado Retroiluminado (0x00050021)"
            : "Brilho do Teclado Retroiluminado";
        DimmingTitleText.Text = tech
            ? "Escurecimento Sem Cintilação (GDI SetDeviceGammaRamp)"
            : "Escurecimento Sem Cintilação";
        DimmingDescText.Text = tech
            ? "Reduz o brilho por rampa gama suave sem alterar o PWM (GDI SetDeviceGammaRamp)."
            : "Reduz o brilho suavemente pela tela, ideal para usar à noite sem forçar a vista.";
        RefreshKeyboardBacklightUi();
        RefreshExtraPanelToggles();

        FnLockTitleText.Text = tech ? "Hardware Fn-Lock (0x00100023)" : "Trava das Teclas F1–F12 (Fn-Lock)";
        FnPolarityExpander.Header = tech
            ? "Assistente de Validação T4 — Polaridade do Fn-Lock (ASUS ATKACPI)"
            : "As teclas F1–F12 ficaram invertidas?";
        MicLedTitleText.Text = tech ? "LED de Microfone Mudo (0x00040017)" : "Luz Indicadora de Microfone Mudo";
        FnF12TitleText.Text = tech
            ? "Ação da Tecla Especial Fn+F12 (EventID 134 — Modo Exclusivo)"
            : "Atalho Fn+F12";
        UpdateFnF12CustomVisibility();
    }

    private void UpdateFnF12CustomVisibility()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        string action = (FnF12ActionCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "OpenApp";
        bool isCustom = string.Equals(action, "Custom", StringComparison.OrdinalIgnoreCase);
        FnF12CustomRowPanel.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        SaveFnF12Btn.Visibility = (isCustom || tech) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AutoRefreshToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = AutoRefreshToggle.IsChecked == true;
        AppState.Instance.Config.Update(c => c.AutoRefreshRateEnabled = on);
        AppState.Instance.DisplayRefresh.EvaluateNow();
        StatusText.Text = AppState.Instance.DisplayRefresh.StatusSummary;
        ApplyTechText();
    }

    private void RefreshRatesCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        int acHz = (AcRefreshCombo.SelectedItem as ComboBoxItem)?.Tag is int a ? a : 0;
        int dcHz = (DcRefreshCombo.SelectedItem as ComboBoxItem)?.Tag is int d ? d : 60;
        AppState.Instance.Config.Update(c =>
        {
            c.AcRefreshRateHz = acHz;
            c.DcRefreshRateHz = dcHz;
        });
        if (AppState.Instance.Config.Current.AutoRefreshRateEnabled)
            AppState.Instance.DisplayRefresh.EvaluateNow();
    }

    private void ApplyRefreshNow_Click(object sender, RoutedEventArgs e)
    {
        AppState.Instance.DisplayRefresh.EvaluateNow();
        var info = DisplayRefreshService.GetCurrentDisplayInfo();
        bool onAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        int target = onAc
            ? (AppState.Instance.Config.Current.AcRefreshRateHz > 0 ? AppState.Instance.Config.Current.AcRefreshRateHz : info.SupportedRates.Max())
            : AppState.Instance.Config.Current.DcRefreshRateHz;
        StatusText.Text = AppState.Instance.DisplayRefresh.ApplyRefreshRate(target).Message;
        ApplyTechText();
    }

    private void KbdLevel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } && int.TryParse(raw, out int level))
        {
            var res = AppState.Instance.AtkAcpi.SetKeyboardBacklightLevel(level);
            if (res.Success)
            {
                AppState.Instance.Config.Update(c => c.KeyboardBacklightLevel = level);
                HighlightKbdButton(level);
            }
            StatusText.Text = res.Message;
        }
    }

    private void SplendidNormal_Click(object sender, RoutedEventArgs e) => ApplySplendid("Normal");
    private void SplendidVivid_Click(object sender, RoutedEventArgs e) => ApplySplendid("Vívido");
    private void SplendidEyeCare_Click(object sender, RoutedEventArgs e) => ApplySplendid("Eye Care");
    private void SplendidMono_Click(object sender, RoutedEventArgs e) => ApplySplendid("Monocromático");

    private void ApplySplendid(string mode) =>
        StatusText.Text = AppState.Instance.SplendidAndHotkeys.ApplySplendidMode(mode).Message;

    private void FnLockToggle_Click(object sender, RoutedEventArgs e) => SetFnLock(FnLockToggle.IsChecked == true);

    private void SetFnLock(bool on)
    {
        var res = AppState.Instance.AtkAcpi.SetFnLock(on, AppState.Instance.Config.Current.FnLockInverted);
        if (res.Success)
        {
            AppState.Instance.Config.Update(c => c.FnLockEnabled = on);
        }
        else
        {
            _loading = true;
            FnLockToggle.IsChecked = AppState.Instance.Config.Current.FnLockEnabled;
            _loading = false;
        }
        StatusText.Text = res.Message;
    }

    private void FnLockInverted_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool inv = FnLockInvertedCheck.IsChecked == true;
        AppState.Instance.Config.Update(c => c.FnLockInverted = inv);
        StatusText.Text = $"Inversão do Fn-Lock {(inv ? "ativada" : "desativada")}.";
    }

    private void MicLedOn_Click(object sender, RoutedEventArgs e)
    {
        var res = AppState.Instance.AtkAcpi.SetMicMuteLed(true);
        StatusText.Text = res.Message;
        if (res.Success)
        {
            BtnMicOn.Appearance = ControlAppearance.Primary;
            BtnMicOff.Appearance = ControlAppearance.Secondary;
        }
    }

    private void MicLedOff_Click(object sender, RoutedEventArgs e)
    {
        var res = AppState.Instance.AtkAcpi.SetMicMuteLed(false);
        StatusText.Text = res.Message;
        if (res.Success)
        {
            BtnMicOn.Appearance = ControlAppearance.Secondary;
            BtnMicOff.Appearance = ControlAppearance.Primary;
        }
    }

    private void FnF12ActionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateFnF12CustomVisibility();
        if (_loading) return;

        string action = (FnF12ActionCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "OpenApp";
        if (!string.Equals(action, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            AppState.Instance.Config.Update(c => c.FnF12Action = action);
            StatusText.Text = "Ação da tecla Fn+F12 atualizada automaticamente.";
        }
    }

    private void BrowseFnF12Exe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Escolher aplicativo para abrir com Fn+F12",
            Filter = "Aplicativos (*.exe)|*.exe|Todos os arquivos (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() == true)
        {
            FnF12CustomBox.Text = dlg.FileName;
            SaveFnF12_Click(sender, e);
        }
    }

    private void SaveFnF12_Click(object sender, RoutedEventArgs e)
    {
        string action = (FnF12ActionCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "OpenApp";
        string custom = FnF12CustomBox.Text.Trim();
        AppState.Instance.Config.Update(c =>
        {
            c.FnF12Action = action;
            c.FnF12CustomCommand = custom;
        });
        StatusText.Text = "Ação da tecla Fn+F12 salva.";
    }

    private void DimmingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int pct = (int)Math.Round(e.NewValue);
        if (DimmingPercentText is not null)
            DimmingPercentText.Text = $"{pct}%";
        if (!IsLoaded || _loading) return;
        AppState.Instance.Config.Update(c => c.FlickerFreeDimmingPct = pct);
        if (StatusText is not null)
            StatusText.Text = AppState.Instance.FlickerFreeDimming.ApplyPercent(pct).Message;
    }

    private void DimmingReset_Click(object sender, RoutedEventArgs e)
    {
        _loading = true;
        DimmingSlider.Value = 100;
        DimmingPercentText.Text = "100%";
        _loading = false;
        AppState.Instance.Config.Update(c => c.FlickerFreeDimmingPct = 100);
        StatusText.Text = AppState.Instance.FlickerFreeDimming.ApplyPercent(100).Message;
    }

    private void PanelOverdriveToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = PanelOverdriveToggle.IsChecked == true;
        var res = AppState.Instance.AtkAcpi.SetPanelOverdrive(on);
        if (res.Success) AppState.Instance.Config.Update(c => c.PanelOverdriveEnabled = on);
        StatusText.Text = res.Message;
    }

    private void BootSoundToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = BootSoundToggle.IsChecked == true;
        var res = AppState.Instance.AtkAcpi.SetBootSound(on);
        if (res.Success) AppState.Instance.Config.Update(c => c.BootSoundEnabled = on);
        StatusText.Text = res.Message;
    }
}
