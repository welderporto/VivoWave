using System.IO;
using System.Windows;
using System.Windows.Controls;
using VivoWave.Models;
using VivoWave.Services;

namespace VivoWave.Views.Pages;

public partial class GamesPage : Page
{
    private bool _loading = true;
    private List<DiscoveredGame> _discovered = new();

    public GamesPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loading = true;
        AppState.Instance.GameWatcher.ActiveGameChanged += OnActiveGameChanged;
        AppState.Instance.TechnicalDetailsChanged += OnTechChanged;
        AppState.Instance.MetricsOverlay.OverlayStateChanged += OnOverlayStateChanged;
        AppState.Instance.MetricsOverlay.OverlayModeChanged += OnOverlayModeChanged;
        AppState.Instance.MetricsOverlay.DragUnlockedChanged += OnDragUnlockedChanged;

        AutoDetectGamesToggle.IsChecked = AppState.Instance.Config.Current.AutoDetectGamesEnabled;
        LoadOverlayState();
        ApplyTechText();
        RefreshList();
        if (AppState.Instance.GameDiscovery.LastScanResults is { Count: > 0 } prevFound)
        {
            _discovered = prevFound.ToList();
            DiscoveredGamesList.ItemsSource = _discovered;
            DiscoveredGamesList.Visibility = Visibility.Visible;
            AddAllDiscoveredBtn.IsEnabled = true;
            DiscoveredHintText.Text = $"{_discovered.Count} jogo(s) encontrado(s) no computador.";
        }
        UpdateActiveBanner(AppState.Instance.GameWatcher.ActiveRule);
        _loading = false;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.GameWatcher.ActiveGameChanged -= OnActiveGameChanged;
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
        AppState.Instance.MetricsOverlay.OverlayStateChanged -= OnOverlayStateChanged;
        AppState.Instance.MetricsOverlay.OverlayModeChanged -= OnOverlayModeChanged;
        AppState.Instance.MetricsOverlay.DragUnlockedChanged -= OnDragUnlockedChanged;
        RulesList.ItemsSource = null;
        DiscoveredGamesList.ItemsSource = null;
        _discovered.Clear();
    }

    private void OnDragUnlockedChanged(bool unlocked)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(() => UpdateDragButtonUi(unlocked));
    }

    private void UpdateDragButtonUi(bool unlocked)
    {
        OverlayDragToggleBtn.Content = unlocked ? "Travar posição" : "Destravar para arrastar";
        OverlayDragToggleBtn.Appearance = unlocked
            ? Wpf.Ui.Controls.ControlAppearance.Primary
            : Wpf.Ui.Controls.ControlAppearance.Secondary;
    }

    private void OnOverlayStateChanged(bool on)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(() =>
            {
                _loading = true;
                OverlayToggle.IsChecked = on;
                _loading = false;
            });
    }

    private void OnOverlayModeChanged(string mode)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(() =>
            {
                _loading = true;
                SelectOverlayMode(mode);
                _loading = false;
            });
    }

    private void LoadOverlayState()
    {
        var cfg = AppState.Instance.Config.Current;
        OverlayToggle.IsChecked = cfg.OverlayEnabled;
        OverlayScaleSlider.Value = Math.Clamp(cfg.OverlayScalePercent, 50, 200);
        OverlayScaleText.Text = $"{(int)OverlayScaleSlider.Value}%";
        OverlayOpacitySlider.Value = Math.Clamp(cfg.OverlayOpacityPercent, 35, 100);
        OverlayGameOnlyCheck.IsChecked = cfg.OverlayGameOnly;

        ChkOverlayFps.IsChecked = cfg.OverlayShowFps;
        ChkOverlay1Low.IsChecked = cfg.OverlayShowOnePercentLow;
        ChkOverlayCpu.IsChecked = cfg.OverlayShowCpu;
        ChkOverlayGpu.IsChecked = cfg.OverlayShowGpu;
        ChkOverlayFans.IsChecked = cfg.OverlayShowFans;
        ChkOverlayChart.IsChecked = cfg.OverlayShowChart;
        ChkOverlayPower.IsChecked = cfg.OverlayShowPower;
        ChkOverlayUsage.IsChecked = cfg.OverlayShowUsage;
        ChkOverlayClocks.IsChecked = cfg.OverlayShowClocks;
        ChkOverlayRam.IsChecked = cfg.OverlayShowRam;
        ChkOverlayVram.IsChecked = cfg.OverlayShowVram;
        ChkOverlayDisk.IsChecked = cfg.OverlayShowDisk;
        ChkOverlayNetwork.IsChecked = cfg.OverlayShowNetwork;
        ChkOverlayBattery.IsChecked = cfg.OverlayShowBattery;

        UpdateDragButtonUi(AppState.Instance.MetricsOverlay.IsDragUnlocked);
        SelectOverlayMode(cfg.OverlayMode ?? "Default");
    }

    private void SelectOverlayMode(string mode)
    {
        OverlayCustomizePanel.Visibility = string.Equals(mode, "Custom", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;

        foreach (ComboBoxItem item in OverlayModeCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), mode, StringComparison.OrdinalIgnoreCase))
            {
                OverlayModeCombo.SelectedItem = item;
                return;
            }
        }
        if (OverlayModeCombo.Items.Count > 1) OverlayModeCombo.SelectedIndex = 1;
    }

    private void OnTechChanged(bool _)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(ApplyTechText);
    }

    private void ApplyTechText()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        HeaderSubtitleText.Text = tech
            ? "Detecta processos (.exe) por catálogo/DX12/Vulkan ou regra manual e alterna ACPI 0x00110019, Overlay, PERFBOOSTMODE e EcoQoS."
            : "Detecta jogos automaticamente ou por regra manual e ajusta energia e ventoinha enquanto você joga.";
        AcpiLabel.Text = tech ? "Modo ACPI (0x00110019):" : "Modo da Ventoinha:";
        GameBoostLabel.Text = tech ? "Turbo / Limite (MHz):" : "Turbo do Processador:";
        GameFreqBox.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;
        GameEcoQoSCheck.Content = tech
            ? "Ativar EcoQoS nos apps da lista de segundo plano enquanto este jogo estiver aberto"
            : "Economizar energia nos apps em segundo plano enquanto este jogo estiver aberto";
        OverlayTitleText.Text = tech
            ? "Overlay de Métricas via ETW DxgKrnl (Zero Injeção)"
            : "Overlay de Métricas em Jogo (OSD)";
        OverlayDescText.Text = tech
            ? $"Mede FPS via ETW Microsoft-Windows-DxgKrnl ({AppState.Instance.MetricsOverlay.FpsBackendStatus}) sem DLL hooking. Use Ctrl+Shift+Alt + arrastar/clicar/roda."
            : "Exibe FPS, temperatura, ventoinha e potência em tempo real sobre o jogo.";
        OverlayHotkeyHintText.Text = tech
            ? "Atalho: Ctrl+Shift+Alt+O • Arrastar em jogo: Ctrl+Shift+Alt + Mouse"
            : "Atalho: Ctrl+Shift+Alt+O";
    }

    private void OverlayToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = OverlayToggle.IsChecked == true;
        StatusText.Text = AppState.Instance.MetricsOverlay.SetEnabled(on).Message;
    }

    private void OverlayModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _loading) return;
        string mode = (OverlayModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Default";
        OverlayCustomizePanel.Visibility = string.Equals(mode, "Custom", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;
        AppState.Instance.MetricsOverlay.SetMode(mode);
        if (StatusText is not null)
            StatusText.Text = $"Layout do Overlay alterado para {(OverlayModeCombo.SelectedItem as ComboBoxItem)?.Content}.";
    }

    private void OverlayDragToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        bool next = !AppState.Instance.MetricsOverlay.IsDragUnlocked;
        AppState.Instance.MetricsOverlay.SetDragUnlocked(next);
        UpdateDragButtonUi(next);
        StatusText.Text = next
            ? "Overlay destravado: clique e arraste o painel na tela para posicionar. Clique em 'Travar posição' ao terminar."
            : "Posição do Overlay travada (cliques voltam a atravessar normalmente nos jogos).";
    }

    private void OverlayCustomizeQuick_Click(object sender, RoutedEventArgs e)
    {
        _loading = true;
        SelectOverlayMode("Custom");
        _loading = false;
        AppState.Instance.MetricsOverlay.SetMode("Custom");
        StatusText.Text = "Modo Personalizado aberto: marque ou desmarque abaixo o que deseja ver no Overlay.";
    }

    private void SnapCorner_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string corner)
        {
            AppState.Instance.MetricsOverlay.SnapToCorner(corner);
            StatusText.Text = "Posição do Overlay ajustada para o canto escolhido.";
        }
    }

    private void OverlayCustomCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SaveCustomOverlayFlags();
        AppState.Instance.MetricsOverlay.RefreshNow();
    }

    private void OverlaySelectAllCustom_Click(object sender, RoutedEventArgs e)
    {
        _loading = true;
        ChkOverlayFps.IsChecked = true;
        ChkOverlay1Low.IsChecked = true;
        ChkOverlayCpu.IsChecked = true;
        ChkOverlayGpu.IsChecked = true;
        ChkOverlayFans.IsChecked = true;
        ChkOverlayChart.IsChecked = true;
        ChkOverlayPower.IsChecked = true;
        ChkOverlayUsage.IsChecked = true;
        ChkOverlayClocks.IsChecked = true;
        ChkOverlayRam.IsChecked = true;
        ChkOverlayVram.IsChecked = true;
        ChkOverlayDisk.IsChecked = true;
        ChkOverlayNetwork.IsChecked = true;
        ChkOverlayBattery.IsChecked = true;
        _loading = false;
        SaveCustomOverlayFlags();
        AppState.Instance.MetricsOverlay.RefreshNow();
        StatusText.Text = "Todos os itens do PC marcados no Overlay Personalizado.";
    }

    private void SaveCustomOverlayFlags()
    {
        AppState.Instance.Config.Update(c =>
        {
            c.OverlayShowFps = ChkOverlayFps.IsChecked == true;
            c.OverlayShowOnePercentLow = ChkOverlay1Low.IsChecked == true;
            c.OverlayShowCpu = ChkOverlayCpu.IsChecked == true;
            c.OverlayShowGpu = ChkOverlayGpu.IsChecked == true;
            c.OverlayShowFans = ChkOverlayFans.IsChecked == true;
            c.OverlayShowChart = ChkOverlayChart.IsChecked == true;
            c.OverlayShowPower = ChkOverlayPower.IsChecked == true;
            c.OverlayShowUsage = ChkOverlayUsage.IsChecked == true;
            c.OverlayShowClocks = ChkOverlayClocks.IsChecked == true;
            c.OverlayShowRam = ChkOverlayRam.IsChecked == true;
            c.OverlayShowVram = ChkOverlayVram.IsChecked == true;
            c.OverlayShowDisk = ChkOverlayDisk.IsChecked == true;
            c.OverlayShowNetwork = ChkOverlayNetwork.IsChecked == true;
            c.OverlayShowBattery = ChkOverlayBattery.IsChecked == true;
        });
    }

    private void OverlayScaleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int val = (int)Math.Round(e.NewValue);
        if (OverlayScaleText is not null)
            OverlayScaleText.Text = $"{val}%";
        if (!IsLoaded || _loading) return;
        AppState.Instance.MetricsOverlay.SetScale(val);
    }

    private void OverlayOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _loading) return;
        AppState.Instance.MetricsOverlay.SetOpacity((int)Math.Round(e.NewValue));
    }

    private void OverlayGameOnlyCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = OverlayGameOnlyCheck.IsChecked == true;
        AppState.Instance.Config.Update(c => c.OverlayGameOnly = on);
        AppState.Instance.MetricsOverlay.RefreshLifecycle();
        StatusText.Text = on
            ? "Overlay configurado para aparecer automaticamente apenas em jogos / apps 3D."
            : "Overlay configurado para permanecer visível sempre que ativado.";
    }

    private void OverlayResetPos_Click(object sender, RoutedEventArgs e)
    {
        AppState.Instance.MetricsOverlay.ResetPosition();
        _loading = true;
        OverlayScaleSlider.Value = 100;
        OverlayScaleText.Text = "100%";
        _loading = false;
        StatusText.Text = "Posição e escala (100%) do Overlay restauradas.";
    }

    private void OnActiveGameChanged(GameProfileRule? rule)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() => UpdateActiveBanner(rule));
    }

    private void UpdateActiveBanner(GameProfileRule? rule)
    {
        var bgRes = rule is null ? "VivoInfoBgBrush" : "VivoSuccessBgBrush";
        var borderRes = rule is null ? "VivoInfoBorderBrush" : "VivoSuccessBorderBrush";
        if (System.Windows.Application.Current?.TryFindResource(bgRes) is System.Windows.Media.Brush bg)
            ActiveRuleBar.Background = bg;
        if (System.Windows.Application.Current?.TryFindResource(borderRes) is System.Windows.Media.Brush bd)
            ActiveRuleBar.BorderBrush = bd;

        ActiveRuleIcon.Foreground = new System.Windows.Media.SolidColorBrush(
            rule is null ? System.Windows.Media.Color.FromRgb(56, 189, 248) : System.Windows.Media.Color.FromRgb(74, 222, 128));
        ActiveRuleMessage.Text = rule is null
            ? "Nenhum jogo ou perfil ativo em execução no momento."
            : $"Ativo agora: {rule.Name} ({rule.ProcessName})";
    }

    private void AutoDetectGamesToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = AutoDetectGamesToggle.IsChecked == true;
        AppState.Instance.Config.Update(c => c.AutoDetectGamesEnabled = on);
        StatusText.Text = on
            ? "Identificador Automático de Jogos ativado."
            : "Identificador Automático de Jogos desativado.";
    }

    private async void ScanGames_Click(object sender, RoutedEventArgs e)
    {
        DiscoveredHintText.Text = "Procurando jogos instalados (Steam, Epic, Riot, GOG, Xbox)...";
        _discovered = await Task.Run(() => AppState.Instance.GameDiscovery.ScanInstalledGames());

        DiscoveredGamesList.ItemsSource = null;
        DiscoveredGamesList.ItemsSource = _discovered;
        bool found = _discovered.Count > 0;
        DiscoveredGamesList.Visibility = found ? Visibility.Visible : Visibility.Collapsed;
        AddAllDiscoveredBtn.IsEnabled = found;

        DiscoveredHintText.Text = found
            ? $"{_discovered.Count} jogo(s) encontrado(s) no computador."
            : "Nenhum jogo das bibliotecas padrão foi encontrado automaticamente. Você pode adicionar manualmente abaixo.";
    }

    private void AddDiscovered_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is DiscoveredGame game)
        {
            if (TryAddDiscoveredGameRule(game))
            {
                RefreshList();
                StatusText.Text = $"Regra adicionada para '{game.Name}'.";
            }
            else
            {
                StatusText.Text = $"'{game.Name}' já está na lista de regras.";
            }
        }
    }

    private void AddAllDiscovered_Click(object sender, RoutedEventArgs e)
    {
        int added = 0;
        foreach (var game in _discovered)
        {
            if (TryAddDiscoveredGameRule(game))
                added++;
        }
        RefreshList();
        StatusText.Text = added > 0
            ? $"{added} jogo(s) adicionado(s) às regras personalizadas."
            : "Todos os jogos detectados já estavam na sua lista.";
    }

    private static bool TryAddDiscoveredGameRule(DiscoveredGame game)
    {
        string norm = EcoQoSService.NormalizeName(game.ProcessName);
        if (AppState.Instance.Config.Current.GameProfiles.Any(r =>
            string.Equals(EcoQoSService.NormalizeName(r.ProcessName), norm, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        AppState.Instance.Config.Update(c => c.GameProfiles.Add(new GameProfileRule
        {
            Enabled = true,
            Name = game.Name,
            ProcessName = game.ProcessName,
            AcpiMode = c.AutoGameAcpiMode,
            WindowsOverlayGuid = c.AutoGameOverlayGuid,
            PerfBoostMode = c.AutoGameBoostMode,
            ProcFreqMaxMhz = 0,
            ThrottleBackgroundProcesses = c.AutoGameThrottleBackground
        }));
        return true;
    }

    private void RefreshList()
    {
        var items = AppState.Instance.Config.Current.GameProfiles.ToList();
        RulesList.ItemsSource = null;
        RulesList.ItemsSource = items;
        bool has = items.Count > 0;
        RulesList.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        EmptyRulesBox.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Programas (*.exe)|*.exe",
            Title = "Selecione o executável do jogo ou aplicativo"
        };
        if (dlg.ShowDialog() == true)
        {
            GameProcBox.Text = Path.GetFileName(dlg.FileName);
            if (string.IsNullOrWhiteSpace(GameNameBox.Text))
                GameNameBox.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
        }
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        string proc = GameProcBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(proc))
        {
            StatusText.Text = "Informe o nome do programa ou clique em 'Procurar...' para escolher o executável.";
            return;
        }

        string normalizedProc = EcoQoSService.NormalizeName(proc);
        if (AppState.Instance.Config.Current.GameProfiles.Any(r =>
            string.Equals(EcoQoSService.NormalizeName(r.ProcessName), normalizedProc, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText.Text = $"Já existe uma regra cadastrada para '{normalizedProc}'. Remova a anterior antes de recriar.";
            return;
        }

        string name = string.IsNullOrWhiteSpace(GameNameBox.Text) ? normalizedProc : GameNameBox.Text.Trim();
        int acpi = int.TryParse((GameAcpiCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int am) ? am : 2;
        string ov = (GameOverlayCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? WindowsPowerService.OverlayBestPerformance.ToString("D");
        int boost = int.TryParse((GameBoostCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int bm) ? bm : 2;
        int freq = int.TryParse(GameFreqBox.Text, out int fm) ? (fm <= 0 ? 0 : Math.Clamp(fm, 400, 4500)) : 0;

        AppState.Instance.Config.Update(c => c.GameProfiles.Add(new GameProfileRule
        {
            Enabled = true,
            Name = name,
            ProcessName = proc,
            AcpiMode = acpi,
            WindowsOverlayGuid = ov,
            PerfBoostMode = boost,
            ProcFreqMaxMhz = freq,
            ThrottleBackgroundProcesses = GameEcoQoSCheck.IsChecked == true
        }));

        GameNameBox.Text = string.Empty;
        GameProcBox.Text = string.Empty;
        StatusText.Text = $"Regra adicionada para '{name}'.";
        RefreshList();
    }

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is GameProfileRule rule)
        {
            AppState.Instance.Config.Update(c => c.GameProfiles.Remove(rule));
            StatusText.Text = $"Regra '{rule.Name}' removida.";
            RefreshList();
        }
    }
}
