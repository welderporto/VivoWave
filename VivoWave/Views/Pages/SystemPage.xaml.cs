using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using VivoWave.Services;

namespace VivoWave.Views.Pages;

public partial class SystemPage : Page
{
    private bool _loading;

    public SystemPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.TechnicalDetailsChanged += OnTechChanged;
        AppState.Instance.ExternalMonitor.StatusChanged += OnExternalMonitorStatusChanged;
        RefreshAll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
        AppState.Instance.ExternalMonitor.StatusChanged -= OnExternalMonitorStatusChanged;
    }

    private void OnExternalMonitorStatusChanged(string text)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(() => ExternalMonitorStatusText.Text = text);
    }

    private void OnTechChanged(bool _)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(RefreshAll);
    }

    private void RefreshAll()
    {
        _loading = true;
        bool tech = AppState.Instance.ShowTechnicalDetails;
        ShowTechToggle.IsChecked = tech;

        string themeMode = AppState.Instance.CurrentThemeMode;
        foreach (ComboBoxItem item in ThemeCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), themeMode, StringComparison.OrdinalIgnoreCase))
            {
                ThemeCombo.SelectedItem = item;
                break;
            }
        }
        if (ThemeCombo.SelectedIndex < 0) ThemeCombo.SelectedIndex = 0;

        string trayMode = AppState.Instance.Config.Current.TrayIconMode ?? "Logo";
        foreach (ComboBoxItem item in TrayIconCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), trayMode, StringComparison.OrdinalIgnoreCase))
            {
                TrayIconCombo.SelectedItem = item;
                break;
            }
        }
        if (TrayIconCombo.SelectedIndex < 0) TrayIconCombo.SelectedIndex = 0;

        bool isAdmin = AsusServicesManager.IsAdministrator();
        AdminAccessCard.Visibility = isAdmin ? Visibility.Collapsed : Visibility.Visible;
        if (!isAdmin)
        {
            AdminStatusText.Text = "Nível de acesso: Usuário Padrão (algumas funções exigem Administrador)";
            ElevateBtn.IsEnabled = true;
        }

        HeaderTitleText.Text = tech ? "Configurações, Serviços & Diagnóstico" : "Configurações";
        ExclusiveTitleText.Text = tech
            ? "Modo Exclusivo Reversível (MyASUS ↔ VivoWave)"
            : "Controle Completo";
        int installedCount = AppState.Instance.AsusServices.CountInstalledMyAsusServices();
        ExclusiveDescText.Text = tech
            ? (installedCount > 0
                ? $"Pausar os {installedCount} serviços MyASUS/SCI instalados reduz uso de RAM em segundo plano e evita conflitos em {AppState.Instance.AtkAcpi.DetectedThermalEndpointLabel} e 0x00120057. O driver base ACPI\\ASUS2018 e o AsusPTPService (Touchpad) são preservados."
                : "Nenhum serviço residente do MyASUS foi encontrado; o controle via ATKACPI já atua diretamente preservando o driver ACPI\\ASUS2018.")
            : "Pause os serviços do MyASUS para ajustar a ventoinha e o limite de carga pelo VivoWave. Você pode reativar os serviços aqui.";
        AutoStartDescText.Text = tech
            ? "Cria VivoWave_AutoStart no Agendador de Tarefas com privilégio máximo sem UAC."
            : "Abre o aplicativo minimizado na bandeja do relógio ao ligar o computador.";
        RestoreBaselineDescText.Text = tech
            ? "Reverte Overlay AC/DC, PERFBOOSTMODE, PROCFREQMAX e HIBERNATEIDLE para o snapshot capturado na primeira abertura."
            : "Reverte os ajustes de energia e hibernação para como estavam antes de abrir o aplicativo pela primeira vez.";

        ExclusiveCard.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;
        ServicesList.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;
        AcpiDiagSection.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;
        TestSupabaseBtn.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;
        RefreshServicesBtn.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;

        RefreshServices();

        AutoStartToggle.IsChecked = AppState.Instance.Tray.IsAutoStartTaskRegistered();
        MinimizeTrayToggle.IsChecked = AppState.Instance.Config.Current.MinimizeToTrayOnClose;
        ExternalMonitorToggle.IsChecked = AppState.Instance.Config.Current.ExternalMonitorClamshellEnabled;
        ExternalMonitorStatusText.Text = AppState.Instance.ExternalMonitor.StatusSummary;

        var cfg = AppState.Instance.Config.Current;
        CloudDiagnosticsToggle.IsChecked = cfg.CloudDiagnosticsEnabled;
        UpdateTermsStatusText();

        if (tech) RunDiag();
        if (AppState.Instance.ConsumePendingActionMessage() is string pendingMsg && !string.IsNullOrWhiteSpace(pendingMsg))
            StatusText.Text = pendingMsg;
        _loading = false;
    }

    private void RefreshServices()
    {
        var list = AppState.Instance.AsusServices.GetStatuses();
        int installed = AppState.Instance.AsusServices.CountInstalledMyAsusServices();
        int running = list.Count(s => !s.IsTouchpadService && s.Status == "Running");
        bool exclusivePref = AppState.Instance.IsExclusiveModeActive;

        if (installed == 0)
        {
            PauseAsusBtn.Content = "Controle Completo ativo";
            PauseAsusBtn.Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary;
            AsusSummaryText.Text = "Status atual: Nenhum serviço em segundo plano do MyASUS instalado (controle direto pelo ATKACPI).";
        }
        else if (running == 0)
        {
            PauseAsusBtn.Content = "Controle Completo ativo";
            PauseAsusBtn.Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary;
            AsusSummaryText.Text = AppState.Instance.SessionOnlyExclusiveMode
                ? $"Status atual: Controle Completo ATIVO apenas nesta sessão — 0 de {installed} serviços do MyASUS em execução (todos pausados; touchpad preservado)."
                : $"Status atual: Controle Completo ATIVO — 0 de {installed} serviços do MyASUS em execução (todos pausados; touchpad preservado).";
        }
        else if (exclusivePref)
        {
            PauseAsusBtn.Content = "Pausar serviços ativos novamente";
            PauseAsusBtn.Appearance = Wpf.Ui.Controls.ControlAppearance.Primary;
            AsusSummaryText.Text = $"Status atual: Controle Parcial ({running} de {installed} serviço(s) do MyASUS voltou a rodar em segundo plano).";
        }
        else
        {
            PauseAsusBtn.Content = "Ativar Controle Completo";
            PauseAsusBtn.Appearance = Wpf.Ui.Controls.ControlAppearance.Primary;
            AsusSummaryText.Text = $"Status atual: Modo Seguro ({running} de {installed} serviços do MyASUS em execução).";
        }

        ServicesList.ItemsSource = null;
        ServicesList.ItemsSource = list;
    }

    private void RunDiag()
    {
        AcpiDiagList.ItemsSource = null;
        AcpiDiagList.ItemsSource = AppState.Instance.AtkAcpi.RunReadOnlyDiagnostics();
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        string mode = (ThemeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "System";
        AppState.Instance.SetThemeMode(mode, persist: true);
        StatusText.Text = $"Tema atualizado para {(ThemeCombo.SelectedItem as ComboBoxItem)?.Content}.";
    }

    private void ShowTechToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool show = ShowTechToggle.IsChecked == true;
        AppState.Instance.SetShowTechnicalDetails(show, persist: true);
        StatusText.Text = show
            ? "Detalhes técnicos e painel de diagnóstico ativados."
            : "Interface limpa restaurada (códigos técnicos ocultos).";
    }

    private void ReplayIntro_Click(object sender, RoutedEventArgs e)
    {
        AppState.Instance.RequestReplayOnboarding();
    }

    private void ExternalMonitorToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = ExternalMonitorToggle.IsChecked == true;
        AppState.Instance.Config.Update(c => c.ExternalMonitorClamshellEnabled = on);
        AppState.Instance.ExternalMonitor.EvaluateNow();
        ExternalMonitorStatusText.Text = AppState.Instance.ExternalMonitor.StatusSummary;
        StatusText.Text = on
            ? "Modo Monitor Externo (Tampa Fechada) ativado."
            : "Modo Monitor Externo desativado.";
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (!AppState.Instance.RequestElevationAndExit(null, "System"))
            StatusText.Text = "Abertura como Administrador cancelada.";
    }

    private void PauseAsus_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ExclusiveModeDialog { Owner = Window.GetWindow(this) };
        dlg.ShowDialog();
        if (dlg.SelectedChoice == ExclusiveModeChoice.Cancel)
            return;

        bool always = dlg.SelectedChoice == ExclusiveModeChoice.Always;
        if (!AsusServicesManager.IsAdministrator())
        {
            if (!AppState.Instance.RequestElevationAndExit(always ? "pause-asus-always" : "pause-asus-once", "System"))
                StatusText.Text = "Permissão de Administrador cancelada.";
            return;
        }

        var res = AppState.Instance.ActivateExclusiveMode(always);
        StatusText.Text = res.Message;
        RefreshServices();
        if (Window.GetWindow(this) is MainWindow mw)
            mw.RefreshControlStatusFromChild();
        _loading = true;
        AutoStartToggle.IsChecked = AppState.Instance.Tray.IsAutoStartTaskRegistered();
        _loading = false;
    }

    private void RestoreAsus_Click(object sender, RoutedEventArgs e)
    {
        if (!AsusServicesManager.IsAdministrator())
        {
            if (!AppState.Instance.RequestElevationAndExit("restore-asus", "System"))
                StatusText.Text = "Permissão de Administrador cancelada.";
            return;
        }

        var res = AppState.Instance.DeactivateExclusiveMode();
        StatusText.Text = res.Message;
        RefreshServices();
        if (Window.GetWindow(this) is MainWindow mw)
            mw.RefreshControlStatusFromChild();
    }

    private void RefreshServices_Click(object sender, RoutedEventArgs e) => RefreshServices();

    private void AutoStartToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool want = AutoStartToggle.IsChecked == true;
        if (!AsusServicesManager.IsAdministrator())
        {
            if (!AppState.Instance.RequestElevationAndExit(want ? "enable-autostart" : "disable-autostart", "System"))
            {
                _loading = true;
                AutoStartToggle.IsChecked = AppState.Instance.Tray.IsAutoStartTaskRegistered();
                _loading = false;
                StatusText.Text = "Permissão de Administrador cancelada.";
            }
            return;
        }

        var res = AppState.Instance.Tray.SetAutoStartTask(want);
        StatusText.Text = res.Message;
        if (!res.Success)
        {
            _loading = true;
            AutoStartToggle.IsChecked = AppState.Instance.Tray.IsAutoStartTaskRegistered();
            _loading = false;
        }
    }

    private void MinimizeTrayToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = MinimizeTrayToggle.IsChecked == true;
        AppState.Instance.Config.Update(c => c.MinimizeToTrayOnClose = on);
    }

    private void RestoreBaseline_Click(object sender, RoutedEventArgs e)
    {
        var baseline = AppState.Instance.Config.Current.BaselineSnapshot;
        if (baseline is null)
        {
            StatusText.Text = "Configuração inicial ainda não encontrada.";
            return;
        }
        StatusText.Text = AppState.Instance.WindowsPower.RestoreBaseline(baseline).Message;
    }

    private void TrayIconCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        string mode = (TrayIconCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Logo";
        AppState.Instance.Config.Update(c => c.TrayIconMode = mode);
        AppState.Instance.Tray.RefreshTrayIcon();
        StatusText.Text = $"Ícone da bandeja alterado para {(TrayIconCombo.SelectedItem as ComboBoxItem)?.Content}.";
    }

    private void ExportConfig_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportar configurações do VivoWave",
            Filter = "Arquivos JSON (*.json)|*.json",
            FileName = $"vivowave-config-{DateTime.Now:yyyyMMdd}.json"
        };
        if (dlg.ShowDialog() != true) return;
        StatusText.Text = AppState.Instance.Config.ExportTo(dlg.FileName).Message;
    }

    private void ImportConfig_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Importar configurações do VivoWave",
            Filter = "Arquivos JSON (*.json)|*.json"
        };
        if (dlg.ShowDialog() != true) return;
        var res = AppState.Instance.Config.ImportFrom(dlg.FileName);
        if (res.Success)
        {
            AppState.Instance.ApplyImportedConfig();
            RefreshAll();
        }
        StatusText.Text = res.Message;
    }

    private void UpdateTermsStatusText()
    {
        var cfg = AppState.Instance.Config.Current;
        string acceptedPart = AppState.Instance.SupabaseTelemetry.HasAcceptedCurrentTerms
            ? $"Termos aceitos (v{SupabaseTelemetryService.CurrentTermsVersion})"
            : "Termos aguardando aceite";
        string sendPart = cfg.CloudDiagnosticsEnabled
            ? "Envio de logs de erro e diagnóstico anônimo ativo"
            : "Envio remoto de diagnóstico desativado";
        TermsStatusText.Text = $"{acceptedPart} • {sendPart}";
    }

    private void CloudDiagnosticsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = CloudDiagnosticsToggle.IsChecked == true;
        AppState.Instance.Config.Update(c => c.CloudDiagnosticsEnabled = on);
        UpdateTermsStatusText();
        StatusText.Text = on
            ? "Envio anônimo de logs de erro e diagnóstico ativado."
            : "Envio remoto de diagnóstico desativado.";
    }

    private void OpenTerms_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new TermsPrivacyWindow(reviewOnly: true) { Owner = Window.GetWindow(this) };
        dlg.ShowDialog();
    }

    private async void TestSupabase_Click(object sender, RoutedEventArgs e)
    {
        TestSupabaseBtn.IsEnabled = false;
        StatusText.Text = "Testando conexão segura com o servidor de diagnóstico...";
        try
        {
            var res = await AppState.Instance.SupabaseTelemetry.TestConnectionAsync();
            StatusText.Text = res.Message;
        }
        finally
        {
            TestSupabaseBtn.IsEnabled = true;
        }
    }

    private void RunAcpiDiag_Click(object sender, RoutedEventArgs e)
    {
        RunDiag();
        StatusText.Text = "Diagnóstico ACPI somente leitura atualizado.";
    }
}
