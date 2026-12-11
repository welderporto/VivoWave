using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using VivoWave.Models;
using VivoWave.Services;

namespace VivoWave.Views.Pages;

public partial class ApuTuningPage : Page
{
    private bool _loading;

    public ApuTuningPage()
    {
        _loading = true;
        InitializeComponent();
        _loading = false;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.ApuTuning.StatusChanged += OnApuStatusChanged;
        AppState.Instance.TechnicalDetailsChanged += OnTechChanged;
        AppState.Instance.ExternalMonitor.LidStateChanged += OnLidStateChanged;
        LoadState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.ApuTuning.StatusChanged -= OnApuStatusChanged;
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
        AppState.Instance.ExternalMonitor.LidStateChanged -= OnLidStateChanged;
    }

    private void OnTechChanged(bool _)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(ApplyTechVisibility);
    }

    private void OnLidStateChanged(bool _)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(ApplyLidLimitsToUi);
    }

    private void OnApuStatusChanged(string status)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(() => AdaptiveLiveText.Text = $"Status: {status}");
    }

    private void LoadState()
    {
        _loading = true;
        var cfg = AppState.Instance.Config.Current;

        ActivePresetBadge.Text = $"Ativo: {FormatPresetName(cfg.ActiveApuPreset)}";
        AdaptiveToggle.IsChecked = cfg.AdaptiveModeEnabled;
        AdaptiveLiveText.Text = $"Status: {AppState.Instance.ApuTuning.AdaptiveRuntimeStatus}";

        AdaptiveTempSlider.Value = Math.Clamp(cfg.AdaptiveTargetTempC, 70, 95);
        AdaptiveMinFreqSlider.Value = Math.Clamp(cfg.AdaptiveMinFreqMhz, 1600, 3000);
        AdaptiveMaxFreqSlider.Value = Math.Clamp(cfg.AdaptiveMaxFreqMhz, 2400, 4500);
        AdaptiveMinPowerSlider.Value = Math.Clamp(cfg.AdaptiveMinPowerW, 10, 18);
        AdaptiveIntervalSlider.Value = Math.Clamp(cfg.AdaptiveIntervalSec, 2, 10);

        EnablePawnCheck.IsChecked = cfg.EnablePawnIoOptional;
        AutoReapplyPawnCheck.IsChecked = cfg.PawnAutoReapplyEnabled;
        SmuBinPathBox.Text = cfg.PawnRyzenSmuBinPath;
        PawnReapplySlider.Value = Math.Clamp(cfg.PawnReapplySec, 10, 60);

        AdaptiveHighPowerRiskCheck.IsChecked = cfg.HighPowerRiskAccepted;
        PawnHighPowerRiskCheck.IsChecked = cfg.HighPowerRiskAccepted;

        ApplyLidLimitsToUi();
        RefreshPawnUiState();
        ApplyTechVisibility();
        UpdateHighPowerWarnings();
        _loading = false;
    }

    private void ApplyTechVisibility()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        bool pawnEnabled = AppState.Instance.Config.Current.EnablePawnIoOptional;

        var hw = AppState.Instance.Hardware;
        string cpuShort = string.IsNullOrWhiteSpace(hw.CpuName) ? "CPU" : hw.CpuName;
        HeaderTitleText.Text = tech ? $"APU Tuning — {cpuShort} (AATU / UXTU)" : "Ajuste do Processador";
        HeaderSubtitleText.Text = tech
            ? $"Recursos seguros adaptados do UXTU V26.3.2 para o chassi {hw.ShortSubtitle}."
            : "Perfis prontos e ajuste automático de temperatura para equilibrar silêncio, bateria e desempenho.";

        PresetsTitleText.Text = tech ? "Presets Prontos Calibrados (15 W – 25 W cTDP)" : "Perfis Prontos";
        PresetsHintText.Text = tech
            ? $"Os presets genéricos do UXTU enviam correntes VRM elevadas e alvos de 95–100 °C. Abaixo estão perfis conservadores calibrados para {hw.ShortSubtitle}."
            : "Escolha o comportamento do seu notebook com 1 clique. Todos os limites são seguros para o sistema de refrigeração.";

        BtnEco.Content = tech ? "Eco / Silencioso (12W • 75 °C)" : "Silencioso / Economia";
        BtnBalanced.Content = tech ? "Equilibrado (15–18W • 82 °C)" : "Equilibrado";
        BtnPerf.Content = tech ? "Desempenho (22–25W • 88 °C)" : "Desempenho Máximo";

        var smuPowerVis = (tech || pawnEnabled) ? Visibility.Visible : Visibility.Collapsed;
        AdaptiveMinPowerPrompt.Visibility = smuPowerVis;
        AdaptiveMinPowerSlider.Visibility = smuPowerVis;
        AdaptiveMinPowerPill.Visibility = smuPowerVis;
        AdaptiveMaxPowerPrompt.Visibility = smuPowerVis;
        AdaptiveMaxPowerSlider.Visibility = smuPowerVis;
        AdaptiveMaxPowerPill.Visibility = smuPowerVis;

        var techOnlyVis = tech ? Visibility.Visible : Visibility.Collapsed;
        AdaptiveIntervalPrompt.Visibility = techOnlyVis;
        AdaptiveIntervalSlider.Visibility = techOnlyVis;
        AdaptiveIntervalPill.Visibility = techOnlyVis;
        PawnReapplyPrompt.Visibility = techOnlyVis;
        PawnReapplySlider.Visibility = techOnlyVis;
        PawnReapplyPill.Visibility = techOnlyVis;
        TestSmuReadButton.Visibility = techOnlyVis;
        SavePawnPrefsButton.Visibility = techOnlyVis;

        ApplySmuNowButton.Content = tech ? "Aplicar limites agora" : "Aplicar e salvar";

        bool installed = AppState.Instance.PawnIo.IsPawnIoInstalled();
        bool moduleMissing = AppState.Instance.PawnIo.ResolveRyzenSmuBinPath(AppState.Instance.Config.Current.PawnRyzenSmuBinPath) is null;
        PawnAdvancedModulePanel.Visibility = (tech || !installed || moduleMissing) ? Visibility.Visible : Visibility.Collapsed;
        PawnWarnBanner.Visibility = (tech || !installed) ? Visibility.Visible : Visibility.Collapsed;
        PawnWarnBannerText.Text = tech
            ? "Utiliza o driver assinado WHQL PawnIO para controle direto de potência e temperatura em processadores AMD Ryzen. Aviso: o anti-cheat FACEIT bloqueia jogos enquanto o PawnIO estiver instalado."
            : "Instale o driver oficial para habilitar o ajuste avançado de energia. Aviso: o anti-cheat FACEIT bloqueia jogos enquanto ele estiver instalado.";

        PawnExpander.Header = tech
            ? "Controle Manual AMD SMU via PawnIO (Socket FP6)"
            : "Ajuste Avançado de Energia e Temperatura";
        if (tech || pawnEnabled || (AppState.Instance.Hardware.IsAmdCpu && !installed))
            PawnExpander.IsExpanded = true;

        ApplyLidLimitsToUi();
        RefreshPawnUiState();

        TechExclusionsExpander.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyLidLimitsToUi()
    {
        bool prevLoading = _loading;
        _loading = true;
        try
        {
            bool lidClosed = AppState.Instance.ExternalMonitor.IsLidClosed;
            bool tech = AppState.Instance.ShowTechnicalDetails;
            var cfg = AppState.Instance.Config.Current;

            int maxTctl = lidClosed ? PawnIoOptionalService.MaxTctlLidClosedC : PawnIoOptionalService.MaxTctlOpenC;
            int maxStapm = lidClosed ? PawnIoOptionalService.MaxStapmLidClosedW : PawnIoOptionalService.MaxStapmOpenW;
            int maxSlow = lidClosed ? PawnIoOptionalService.MaxSlowLidClosedW : PawnIoOptionalService.MaxSlowOpenW;
            int maxFast = lidClosed ? PawnIoOptionalService.MaxFastLidClosedW : PawnIoOptionalService.MaxFastOpenW;
            int maxSkin = lidClosed ? PawnIoOptionalService.MaxSkinLidClosedC : PawnIoOptionalService.MaxSkinOpenC;

            LidClosedLimitsBanner.Visibility = lidClosed ? Visibility.Visible : Visibility.Collapsed;

            AdaptiveMinPowerPrompt.Text = tech
                ? "STAPM Mínimo SMU (10–18 W):"
                : "Potência Mínima (10–18 W):";
            AdaptiveMaxPowerPrompt.Text = tech
                ? $"STAPM Máximo SMU (15–{maxStapm} W):"
                : $"Potência Máxima (15–{maxStapm} W):";
            AdaptiveMaxPowerSlider.Maximum = maxStapm;
            AdaptiveMaxPowerSlider.Value = Math.Clamp(cfg.AdaptiveMaxPowerW, 15, maxStapm);

            PawnTctlPrompt.Text = tech
                ? $"Tctl Temp Limit ({PawnIoOptionalService.MinTctlC}–{maxTctl} °C):"
                : $"Limite de Temperatura ({PawnIoOptionalService.MinTctlC}–{maxTctl} °C):";
            PawnStapmPrompt.Text = tech
                ? $"STAPM Sustentado ({PawnIoOptionalService.MinStapmW}–{maxStapm} W):"
                : $"Potência Contínua ({PawnIoOptionalService.MinStapmW}–{maxStapm} W):";
            PawnSlowPrompt.Text = tech
                ? $"Slow PPT ({PawnIoOptionalService.MinSlowW}–{maxSlow} W):"
                : $"Potência em Carga Média ({PawnIoOptionalService.MinSlowW}–{maxSlow} W):";
            PawnFastPrompt.Text = tech
                ? $"Fast PPT Boost Curto ({PawnIoOptionalService.MinFastW}–{maxFast} W):"
                : $"Pico Máximo Temporário ({PawnIoOptionalService.MinFastW}–{maxFast} W):";
            PawnSkinPrompt.Text = tech
                ? $"APU Skin Temp Limit ({PawnIoOptionalService.MinSkinC}–{maxSkin} °C):"
                : $"Temperatura da Carcaça ({PawnIoOptionalService.MinSkinC}–{maxSkin} °C):";

            PawnTctlSlider.Maximum = maxTctl;
            PawnStapmSlider.Maximum = maxStapm;
            PawnSlowSlider.Maximum = maxSlow;
            PawnFastSlider.Maximum = maxFast;
            PawnSkinSlider.Maximum = maxSkin;

            PawnTctlSlider.Value = Math.Clamp(cfg.PawnTctlCapC, PawnIoOptionalService.MinTctlC, maxTctl);
            PawnStapmSlider.Value = Math.Clamp(cfg.PawnStapmW, PawnIoOptionalService.MinStapmW, maxStapm);
            PawnSlowSlider.Value = Math.Clamp(cfg.PawnSlowPptW, PawnIoOptionalService.MinSlowW, maxSlow);
            PawnFastSlider.Value = Math.Clamp(cfg.PawnFastPptW, PawnIoOptionalService.MinFastW, maxFast);
            PawnSkinSlider.Value = Math.Clamp(cfg.PawnApuSkinTempC, PawnIoOptionalService.MinSkinC, maxSkin);

            PawnBiasMaxPerfItem.IsEnabled = !lidClosed;
            PawnBiasMaxPerfItem.Content = lidClosed
                ? "Priorizar Desempenho (indisponível com tampa fechada)"
                : "Priorizar Desempenho";
            string displayBias = lidClosed && string.Equals(cfg.PawnPowerBias, "MaxPerformance", StringComparison.OrdinalIgnoreCase)
                ? "Auto"
                : cfg.PawnPowerBias;
            SelectByTag(PawnBiasCombo, displayBias);

            UpdateSliderLabels();
        }
        finally
        {
            _loading = prevLoading;
        }
    }

    private void UpdateSliderLabels()
    {
        if (AdaptiveTempLabel is null || PawnReapplyLabel is null) return;
        AdaptiveTempLabel.Text = $"{(int)AdaptiveTempSlider.Value} °C";
        AdaptiveMinFreqLabel.Text = $"{(int)AdaptiveMinFreqSlider.Value} MHz";
        AdaptiveMaxFreqLabel.Text = $"{(int)AdaptiveMaxFreqSlider.Value} MHz";
        AdaptiveMinPowerLabel.Text = $"{(int)AdaptiveMinPowerSlider.Value} W";
        AdaptiveMaxPowerLabel.Text = $"{(int)AdaptiveMaxPowerSlider.Value} W";
        AdaptiveIntervalLabel.Text = $"{(int)AdaptiveIntervalSlider.Value} s";

        PawnTctlLabel.Text = $"{(int)PawnTctlSlider.Value} °C";
        PawnStapmLabel.Text = $"{(int)PawnStapmSlider.Value} W";
        PawnSlowLabel.Text = $"{(int)PawnSlowSlider.Value} W";
        PawnFastLabel.Text = $"{(int)PawnFastSlider.Value} W";
        PawnSkinLabel.Text = $"{(int)PawnSkinSlider.Value} °C";
        PawnReapplyLabel.Text = $"{(int)PawnReapplySlider.Value} s";
        UpdateHighPowerWarnings();
    }

    private List<string> GetCurrentAdaptiveExceeded() =>
        PawnIoOptionalService.GetExceededAdaptiveSafeLimits(
            (int)AdaptiveTempSlider.Value,
            (int)AdaptiveMaxPowerSlider.Value);

    private List<string> GetCurrentPawnExceeded() =>
        PawnIoOptionalService.GetExceededSafeLimits(
            (int)PawnTctlSlider.Value,
            (int)PawnStapmSlider.Value,
            (int)PawnSlowSlider.Value,
            (int)PawnFastSlider.Value,
            (int)PawnSkinSlider.Value);

    private void UpdateHighPowerWarnings()
    {
        if (AdaptiveHighPowerWarningCard is null || PawnHighPowerWarningCard is null) return;

        string deviceId = AppState.Instance.SupabaseTelemetry.GetOrCreateDeviceSignatureId();

        var adaptiveExceeded = GetCurrentAdaptiveExceeded();
        if (adaptiveExceeded.Count > 0)
        {
            AdaptiveExceededText.Text = $"Acima do padrão: {string.Join(", ", adaptiveExceeded)}.";
            AdaptiveDeviceIdText.Text = $"ID do dispositivo para registro: {deviceId}";
            AdaptiveHighPowerWarningCard.Visibility = Visibility.Visible;
        }
        else
        {
            AdaptiveHighPowerWarningCard.Visibility = Visibility.Collapsed;
        }

        var pawnExceeded = GetCurrentPawnExceeded();
        if (pawnExceeded.Count > 0)
        {
            PawnExceededText.Text = $"Acima do padrão: {string.Join(", ", pawnExceeded)}.";
            PawnDeviceIdText.Text = $"ID do dispositivo para registro: {deviceId}";
            PawnHighPowerWarningCard.Visibility = Visibility.Visible;
        }
        else
        {
            PawnHighPowerWarningCard.Visibility = Visibility.Collapsed;
        }
    }

    private void HighPowerRiskCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool isChecked = (sender as System.Windows.Controls.CheckBox)?.IsChecked == true;

        _loading = true;
        AdaptiveHighPowerRiskCheck.IsChecked = isChecked;
        PawnHighPowerRiskCheck.IsChecked = isChecked;
        _loading = false;

        string deviceId = AppState.Instance.SupabaseTelemetry.GetOrCreateDeviceSignatureId();
        AppState.Instance.Config.Update(c =>
        {
            c.DeviceSignatureId = deviceId;
            c.HighPowerRiskAccepted = isChecked;
            c.HighPowerRiskAcceptedAtUtc = isChecked ? DateTime.UtcNow : c.HighPowerRiskAcceptedAtUtc;
        });

        if (isChecked)
        {
            var combined = GetCurrentAdaptiveExceeded()
                .Concat(GetCurrentPawnExceeded())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (combined.Count > 0)
            {
                var currentLimits = new SmuSafeLimits(
                    (int)PawnTctlSlider.Value,
                    (int)PawnStapmSlider.Value,
                    (int)PawnSlowSlider.Value,
                    (int)PawnFastSlider.Value,
                    (int)PawnSkinSlider.Value,
                    (PawnBiasCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Auto");
                _ = AppState.Instance.SupabaseTelemetry.ReportHighPowerOverrideAsync(
                    "disclaimer_signed",
                    combined,
                    currentLimits,
                    (int)AdaptiveTempSlider.Value,
                    (int)AdaptiveMaxPowerSlider.Value);
            }
            StatusText.Text = $"Ciência de responsabilidade confirmada e ID do dispositivo ({deviceId}) vinculado.";
        }
        else
        {
            StatusText.Text = "Termo para limites acima do padrão desmarcado.";
        }
    }

    private bool EnsureHighPowerConsent(IReadOnlyList<string> exceeded)
    {
        if (exceeded.Count == 0)
            return true;

        UpdateHighPowerWarnings();
        if (AppState.Instance.Config.Current.HighPowerRiskAccepted)
            return true;

        StatusText.Text = "Atenção: você selecionou valores acima do padrão de segurança. Marque a caixa de ciência dos riscos a longo prazo e responsabilidade antes de salvar ou aplicar.";
        return false;
    }

    private void RefreshPawnUiState()
    {
        var cfg = AppState.Instance.Config.Current;
        bool tech = AppState.Instance.ShowTechnicalDetails;
        bool installed = AppState.Instance.PawnIo.IsPawnIoInstalled();
        bool moduleReady = AppState.Instance.PawnIo.ResolveRyzenSmuBinPath(cfg.PawnRyzenSmuBinPath) is not null;

        if (tech)
        {
            PawnStatusText.Text = AppState.Instance.PawnIo.GetStatusSummary(cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
        }
        else if (!installed)
        {
            PawnStatusText.Text = "Driver de controle direto não instalado.";
        }
        else if (!moduleReady)
        {
            PawnStatusText.Text = "Módulo de energia RyzenSMU não localizado automaticamente.";
        }
        else if (cfg.EnablePawnIoOptional)
        {
            PawnStatusText.Text = cfg.PawnAutoReapplyEnabled
                ? "Controle direto ativo com reaplicação automática em segundo plano (incompatível com FACEIT)."
                : "Controle direto ativo e pronto para aplicar limites (incompatível com FACEIT).";
        }
        else
        {
            PawnStatusText.Text = "Pronto para ativar (marque a opção abaixo para usar valores personalizados).";
        }

        PawnStatusDot.Fill = new System.Windows.Media.SolidColorBrush(
            installed && moduleReady
                ? (cfg.EnablePawnIoOptional
                    ? System.Windows.Media.Color.FromRgb(74, 222, 128)
                    : System.Windows.Media.Color.FromRgb(56, 189, 248))
                : System.Windows.Media.Color.FromRgb(251, 191, 36));

        InstallPawnBtn.Visibility = (AppState.Instance.Hardware.IsAmdCpu && !installed)
            ? Visibility.Visible
            : Visibility.Collapsed;
        bool canTrigger = cfg.EnablePawnIoOptional && installed && moduleReady;
        ApplySmuNowButton.IsEnabled = canTrigger;
        TestSmuReadButton.IsEnabled = canTrigger;
        SavePawnPrefsButton.IsEnabled = cfg.EnablePawnIoOptional;
        AutoReapplyPawnCheck.IsEnabled = cfg.EnablePawnIoOptional;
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

    private static string FormatPresetName(string key) => key switch
    {
        "Eco" => "Silencioso / Economia",
        "Balanced" => "Equilibrado",
        "Performance" => "Desempenho Máximo",
        "Custom" => "Personalizado",
        _ => "Padrão"
    };

    private void PresetEco_Click(object sender, RoutedEventArgs e) => ApplyPreset("Eco");
    private void PresetBalanced_Click(object sender, RoutedEventArgs e) => ApplyPreset("Balanced");
    private void PresetPerformance_Click(object sender, RoutedEventArgs e) => ApplyPreset("Performance");
    private void PresetDefault_Click(object sender, RoutedEventArgs e) => ApplyPreset("Default");

    private void ApplyPreset(string key)
    {
        StatusText.Text = AppState.Instance.ApuTuning.ApplyPreset(key);
        LoadState();
    }

    private void AdaptiveSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loading) UpdateSliderLabels();
    }

    private void PawnSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loading) UpdateSliderLabels();
    }

    private void AdaptiveToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = AdaptiveToggle.IsChecked == true;
        var exceeded = GetCurrentAdaptiveExceeded();
        if (on && !EnsureHighPowerConsent(exceeded))
        {
            _loading = true;
            AdaptiveToggle.IsChecked = false;
            _loading = false;
            return;
        }

        if (!on && !EnsureHighPowerConsent(exceeded))
        {
            SaveAdaptiveParams(enableState: false, skipHighPowerIfUnsigned: true);
            StatusText.Text = "Modo Adaptativo desativado.";
            return;
        }

        SaveAdaptiveParams(enableState: on, skipHighPowerIfUnsigned: false);
        if (on && exceeded.Count > 0)
        {
            _ = AppState.Instance.SupabaseTelemetry.ReportHighPowerOverrideAsync(
                "adaptive_enabled",
                exceeded,
                null,
                (int)AdaptiveTempSlider.Value,
                (int)AdaptiveMaxPowerSlider.Value);
        }
        StatusText.Text = on
            ? "Modo Adaptativo ativado (ajustando automaticamente conforme temperatura)."
            : "Modo Adaptativo desativado.";
    }

    private void SaveAdaptive_Click(object sender, RoutedEventArgs e)
    {
        var exceeded = GetCurrentAdaptiveExceeded();
        if (!EnsureHighPowerConsent(exceeded))
            return;

        SaveAdaptiveParams(enableState: AdaptiveToggle.IsChecked == true, skipHighPowerIfUnsigned: false);
        if (exceeded.Count > 0)
        {
            _ = AppState.Instance.SupabaseTelemetry.ReportHighPowerOverrideAsync(
                "adaptive_saved",
                exceeded,
                null,
                (int)AdaptiveTempSlider.Value,
                (int)AdaptiveMaxPowerSlider.Value);
        }
        StatusText.Text = "Parâmetros do Modo Adaptativo salvos.";
    }

    private void SaveAdaptiveParams(bool enableState, bool skipHighPowerIfUnsigned)
    {
        bool lidClosed = AppState.Instance.ExternalMonitor.IsLidClosed;
        int maxPowerCap = lidClosed ? PawnIoOptionalService.MaxStapmLidClosedW : PawnIoOptionalService.MaxStapmOpenW;
        int temp = Math.Clamp((int)AdaptiveTempSlider.Value, 70, 95);
        int minF = Math.Clamp((int)AdaptiveMinFreqSlider.Value, 1600, 3000);
        int maxF = Math.Clamp(Math.Max((int)AdaptiveMaxFreqSlider.Value, minF), 2400, 4500);
        int minP = Math.Clamp((int)AdaptiveMinPowerSlider.Value, 10, 18);
        int maxP = Math.Clamp(Math.Max((int)AdaptiveMaxPowerSlider.Value, minP), 15, maxPowerCap);
        int maxPToSave = PreserveOpenPref(lidClosed, maxP, PawnIoOptionalService.MaxStapmLidClosedW, AppState.Instance.Config.Current.AdaptiveMaxPowerW);
        int interval = Math.Clamp((int)AdaptiveIntervalSlider.Value, 2, 10);

        if (skipHighPowerIfUnsigned)
        {
            temp = Math.Min(temp, PawnIoOptionalService.SafeRefTctlC);
            maxPToSave = Math.Min(maxPToSave, PawnIoOptionalService.SafeRefStapmW);
        }

        AppState.Instance.Config.Update(c =>
        {
            c.AdaptiveModeEnabled = enableState;
            c.AdaptiveTargetTempC = temp;
            c.AdaptiveMinFreqMhz = minF;
            c.AdaptiveMaxFreqMhz = maxF;
            c.AdaptiveMinPowerW = minP;
            c.AdaptiveMaxPowerW = maxPToSave;
            c.AdaptiveIntervalSec = interval;
        });
    }

    private void EnablePawnCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = EnablePawnCheck.IsChecked == true;
        AppState.Instance.Config.Update(c =>
        {
            c.EnablePawnIoOptional = on;
            if (!on) c.PawnAutoReapplyEnabled = false;
        });
        if (!on) AutoReapplyPawnCheck.IsChecked = false;
        RefreshPawnUiState();
        ApplyTechVisibility();
    }

    private void AutoReapplyPawnCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = AutoReapplyPawnCheck.IsChecked == true;
        AppState.Instance.Config.Update(c => c.PawnAutoReapplyEnabled = on);
    }

    private void BrowseSmuBin_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Selecionar módulo RyzenSMU.bin",
            Filter = "PawnIO Module (*.bin)|*.bin|Todos os arquivos (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() == true)
        {
            SmuBinPathBox.Text = dlg.FileName;
            AppState.Instance.Config.Update(c => c.PawnRyzenSmuBinPath = dlg.FileName);
            RefreshPawnUiState();
            StatusText.Text = $"Arquivo selecionado: {dlg.FileName}";
        }
    }

    private async void InstallPawn_Click(object sender, RoutedEventArgs e)
    {
        var confirm = System.Windows.MessageBox.Show(
            "Deseja instalar o driver oficial assinado PawnIO agora?\n\nAviso: o anti-cheat FACEIT bloqueia jogos enquanto o PawnIO estiver instalado. Deseja continuar?",
            "Instalar Driver PawnIO",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question);

        if (confirm != System.Windows.MessageBoxResult.Yes)
            return;

        InstallPawnBtn.IsEnabled = false;
        StatusText.Text = "Preparando instalador oficial do driver PawnIO...";

        try
        {
            string? setupPath = AppState.Instance.PawnIo.FindBundledPawnIoSetupExe();
            if (setupPath is null)
            {
                StatusText.Text = "Baixando instalador oficial PawnIO de github.com/namazso/PawnIO.Setup...";
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "VivoWave",
                    "PawnIO");
                Directory.CreateDirectory(dir);
                setupPath = Path.Combine(dir, "PawnIO_setup.exe");

                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("VivoWave/1.2.0");
                var bytes = await http.GetByteArrayAsync("https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe");
                await File.WriteAllBytesAsync(setupPath, bytes);
            }

            StatusText.Text = "Instalando driver PawnIO em segundo plano (confirme o UAC se solicitado)...";
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = setupPath,
                Arguments = "-install -silent",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });

            if (proc is not null)
                await Task.Run(() => proc.WaitForExit());

            if (AppState.Instance.PawnIo.IsPawnIoInstalled())
            {
                AppState.Instance.Config.Update(c => c.EnablePawnIoOptional = true);
                _loading = true;
                EnablePawnCheck.IsChecked = true;
                _loading = false;
                RefreshPawnUiState();
                ApplyTechVisibility();
                StatusText.Text = "Driver PawnIO instalado e ativado com sucesso.";
            }
            else
            {
                RefreshPawnUiState();
                StatusText.Text = "A instalação do PawnIO não foi concluída. Você pode tentar novamente quando quiser.";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Não foi possível iniciar o instalador do PawnIO: {ex.Message}";
            OpenPawnSite_Click(sender, e);
        }
        finally
        {
            InstallPawnBtn.IsEnabled = true;
        }
    }

    private void OpenPawnSite_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://pawnio.eu") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Não foi possível abrir o navegador: {ex.Message}";
        }
    }

    private static int PreserveOpenPref(bool lidClosed, int uiValue, int lidCap, int savedOpenValue) =>
        (lidClosed && uiValue == lidCap && savedOpenValue > lidCap) ? savedOpenValue : uiValue;

    private SmuSafeLimits SaveAndBuildSmuLimits()
    {
        bool lidClosed = AppState.Instance.ExternalMonitor.IsLidClosed;
        var prev = AppState.Instance.Config.Current;

        int tctl = Math.Clamp((int)PawnTctlSlider.Value, PawnIoOptionalService.MinTctlC, lidClosed ? PawnIoOptionalService.MaxTctlLidClosedC : PawnIoOptionalService.MaxTctlOpenC);
        int stapm = Math.Clamp((int)PawnStapmSlider.Value, PawnIoOptionalService.MinStapmW, lidClosed ? PawnIoOptionalService.MaxStapmLidClosedW : PawnIoOptionalService.MaxStapmOpenW);
        int slow = Math.Clamp(Math.Max((int)PawnSlowSlider.Value, stapm), PawnIoOptionalService.MinSlowW, lidClosed ? PawnIoOptionalService.MaxSlowLidClosedW : PawnIoOptionalService.MaxSlowOpenW);
        int fast = Math.Clamp(Math.Max((int)PawnFastSlider.Value, slow), PawnIoOptionalService.MinFastW, lidClosed ? PawnIoOptionalService.MaxFastLidClosedW : PawnIoOptionalService.MaxFastOpenW);
        int skin = Math.Clamp((int)PawnSkinSlider.Value, PawnIoOptionalService.MinSkinC, lidClosed ? PawnIoOptionalService.MaxSkinLidClosedC : PawnIoOptionalService.MaxSkinOpenC);
        int reapply = Math.Clamp((int)PawnReapplySlider.Value, 10, 60);
        string bias = (PawnBiasCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Auto";
        if (lidClosed && string.Equals(bias, "MaxPerformance", StringComparison.OrdinalIgnoreCase))
            bias = "Auto";
        string binPath = SmuBinPathBox.Text.Trim();

        int saveTctl = PreserveOpenPref(lidClosed, tctl, PawnIoOptionalService.MaxTctlLidClosedC, prev.PawnTctlCapC);
        int saveStapm = PreserveOpenPref(lidClosed, stapm, PawnIoOptionalService.MaxStapmLidClosedW, prev.PawnStapmW);
        int saveSlow = PreserveOpenPref(lidClosed, slow, PawnIoOptionalService.MaxSlowLidClosedW, prev.PawnSlowPptW);
        int saveFast = PreserveOpenPref(lidClosed, fast, PawnIoOptionalService.MaxFastLidClosedW, prev.PawnFastPptW);
        int saveSkin = PreserveOpenPref(lidClosed, skin, PawnIoOptionalService.MaxSkinLidClosedC, prev.PawnApuSkinTempC);
        string saveBias = (lidClosed && string.Equals(bias, "Auto", StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(prev.PawnPowerBias, "MaxPerformance", StringComparison.OrdinalIgnoreCase))
            ? prev.PawnPowerBias
            : bias;

        AppState.Instance.Config.Update(c =>
        {
            c.PawnTctlCapC = saveTctl;
            c.PawnStapmW = saveStapm;
            c.PawnSlowPptW = saveSlow;
            c.PawnFastPptW = saveFast;
            c.PawnApuSkinTempC = saveSkin;
            c.PawnReapplySec = reapply;
            c.PawnPowerBias = saveBias;
            c.PawnRyzenSmuBinPath = binPath;
        });

        return new SmuSafeLimits(tctl, stapm, slow, fast, skin, bias);
    }

    private void SavePawnPrefs_Click(object sender, RoutedEventArgs e)
    {
        var exceeded = GetCurrentPawnExceeded();
        if (!EnsureHighPowerConsent(exceeded))
            return;

        var limits = SaveAndBuildSmuLimits();
        RefreshPawnUiState();
        if (exceeded.Count > 0)
        {
            _ = AppState.Instance.SupabaseTelemetry.ReportHighPowerOverrideAsync(
                "pawn_prefs_saved",
                exceeded,
                limits);
        }
        StatusText.Text = $"Preferências avançadas salvas ({limits.TctlTempC}°C / {limits.StapmW}W).";
    }

    private void ApplySmuNow_Click(object sender, RoutedEventArgs e)
    {
        var exceeded = GetCurrentPawnExceeded();
        if (!EnsureHighPowerConsent(exceeded))
            return;

        var limits = SaveAndBuildSmuLimits();
        var cfg = AppState.Instance.Config.Current;
        if (cfg.EnablePawnIoOptional && AppState.Instance.PawnIo.IsPawnIoInstalled() && !AsusServicesManager.IsAdministrator())
        {
            if (!AppState.Instance.RequestElevationAndExit(null, "ApuTuning"))
                StatusText.Text = "Permissão de Administrador cancelada.";
            return;
        }

        AppState.Instance.Config.Update(c => c.ActiveApuPreset = "Custom");
        ActivePresetBadge.Text = "Ativo: Personalizado";

        var res = AppState.Instance.PawnIo.ApplySafeLimits(limits, isAutoReapply: false, cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
        if (res.Success && exceeded.Count > 0)
        {
            _ = AppState.Instance.SupabaseTelemetry.ReportHighPowerOverrideAsync(
                "pawn_smu_applied",
                exceeded,
                limits);
        }
        StatusText.Text = AppState.Instance.ShowTechnicalDetails && res.Details.Count > 0
            ? $"{res.Summary} [{string.Join("; ", res.Details)}]"
            : res.Summary;
    }

    private void TestSmuRead_Click(object sender, RoutedEventArgs e)
    {
        var cfg = AppState.Instance.Config.Current;
        if (cfg.EnablePawnIoOptional && AppState.Instance.PawnIo.IsPawnIoInstalled() && !AsusServicesManager.IsAdministrator())
        {
            if (!AppState.Instance.RequestElevationAndExit(null, "ApuTuning"))
                StatusText.Text = "Permissão de Administrador cancelada.";
            return;
        }

        var res = AppState.Instance.PawnIo.ReadSmuInfoReadOnly(cfg.EnablePawnIoOptional, SmuBinPathBox.Text.Trim());
        StatusText.Text = res.Message;
    }
}
