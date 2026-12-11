using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using VivoWave.Models;
using VivoWave.Services;
using VivoWave.Views.Pages;
using Wpf.Ui.Controls;

namespace VivoWave.Views;

public partial class MainWindow : FluentWindow
{
    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private static readonly SolidColorBrush DotGreenBrush = CreateFrozenBrush(74, 222, 128);
    private static readonly SolidColorBrush DotYellowBrush = CreateFrozenBrush(251, 191, 36);
    private static readonly SolidColorBrush DotOrangeBrush = CreateFrozenBrush(245, 158, 11);
    private static readonly SolidColorBrush DotRedBrush = CreateFrozenBrush(239, 68, 68);
    private static readonly SolidColorBrush DotBlueBrush = CreateFrozenBrush(56, 189, 248);

    private readonly List<System.Windows.Controls.Button> _navButtons;
    private readonly List<string> _tabOrder;
    private string _currentKey = "Home";
    private string _displayedKey = "Home";
    private System.Windows.Controls.Page? _requestedPage;
    private BitmapSource? _outgoingSnapshot;
    private bool _explicitExit;
    private bool _closingToTray;
    private bool _shutdownOnClose;
    private bool _sidebarCollapsed;
    private bool? _rightRailUserOverride;

    public bool IsRightRailVisible => RightLiveRail.Visibility == Visibility.Visible;
    public event EventHandler<bool>? RightRailVisibilityChanged;

    public MainWindow()
    {
        InitializeComponent();
        _navButtons = CollectNavButtons();
        _tabOrder = _navButtons.Select(button => (string)button.Tag).ToList();

        UpdateWindowTitle(AppState.Instance.ShowTechnicalDetails);

        Loaded += (_, _) =>
        {
            if (IsVisible)
                WindowState = System.Windows.WindowState.Maximized;
            ExecuteStartupPendingActionIfElevated();
            string startTab = AppState.Instance.StartupOpenTab ?? _currentKey;
            AppState.Instance.StartupOpenTab = null;
            NavigateTo(startTab);
            ApplyResponsiveRightRail();
            RefreshQuickHeaderAndRail();
            if (AppState.Instance.Telemetry.Latest is { } snap)
                UpdateLiveTelemetryDisplays(snap);
        };

        SizeChanged += (_, _) =>
        {
            if (_rightRailUserOverride is null)
                ApplyResponsiveRightRail();
        };

        AppState.Instance.TechnicalDetailsChanged += OnTechnicalDetailsChanged;
        AppState.Instance.ThemeChanged += OnThemeChanged;
        AppState.Instance.Telemetry.SnapshotUpdated += OnTelemetrySnapshotUpdated;
        AppState.Instance.GameWatcher.ActiveGameChanged += OnActiveGameChanged;
        AppState.Instance.PresentationMode.StateChanged += OnPresentationStateChanged;
        AppState.Instance.MetricsOverlay.OverlayStateChanged += OnOverlayStateChanged;
        AppState.Instance.ExternalMonitor.StatusChanged += OnExternalMonitorChanged;

        RefreshThemeToggleVisual();
        RefreshSidebarCollapseVisual();
    }

    private List<System.Windows.Controls.Button> CollectNavButtons()
    {
        var list = SideNavScrollPanel.Children.OfType<System.Windows.Controls.Button>().ToList();
        list.Add(NavBtnUpdates);
        list.Add(NavBtnSystem);
        return list;
    }

    private void ExecuteStartupPendingActionIfElevated()
    {
        string? action = AppState.Instance.StartupPendingAction;
        AppState.Instance.StartupPendingAction = null;
        if (string.IsNullOrWhiteSpace(action) || !AsusServicesManager.IsAdministrator())
            return;

        switch (action.ToLowerInvariant())
        {
            case "pause-asus":
            case "pause-asus-always":
            {
                var res = AppState.Instance.ActivateExclusiveMode(always: true);
                AppState.Instance.SetPendingActionMessage(res.Message);
                break;
            }
            case "pause-asus-once":
            {
                var res = AppState.Instance.ActivateExclusiveMode(always: false);
                AppState.Instance.SetPendingActionMessage(res.Message);
                break;
            }
            case "restore-asus":
            {
                var res = AppState.Instance.DeactivateExclusiveMode();
                AppState.Instance.SetPendingActionMessage(res.Message);
                break;
            }
            case "enable-autostart":
            {
                var res = AppState.Instance.Tray.SetAutoStartTask(true);
                AppState.Instance.SetPendingActionMessage(res.Message);
                break;
            }
            case "disable-autostart":
            {
                var res = AppState.Instance.Tray.SetAutoStartTask(false);
                AppState.Instance.SetPendingActionMessage(res.Message);
                break;
            }
            case "unhide-powercfg":
            {
                var res = AppState.Instance.WindowsPower.UnhideAdvancedPowerSettings();
                AppState.Instance.SetPendingActionMessage(res.Message);
                break;
            }
        }
    }

    public void NavigateTo(string key)
    {
        if (string.Equals(_currentKey, key, StringComparison.OrdinalIgnoreCase) && _requestedPage is not null)
            return;

        System.Windows.Controls.Page page = key switch
        {
            "Home" => new HomePage(),
            "Performance" => new PerformancePage(),
            "ApuTuning" => new ApuTuningPage(),
            "Cooling" => new CoolingPage(),
            "Battery" => new BatteryPage(),
            "Games" => new GamesPage(),
            "History" => new HistoryPage(),
            "DisplayInput" => new DisplayInputPage(),
            "Peripherals" => new PeripheralsPage(),
            "Processes" => new ProcessesPage(),
            "Updates" => new UpdatesPage(),
            "System" => new SystemPage(),
            _ => new HomePage()
        };

        ResetTransition();
        if (SystemParameters.ClientAreaAnimation && IsVisible && PageHostFrame.Content is not null &&
            PageHostFrame.ActualWidth >= 1 && PageHostFrame.ActualHeight >= 1)
        {
            var image = new RenderTargetBitmap(
                (int)Math.Ceiling(PageHostFrame.ActualWidth),
                (int)Math.Ceiling(PageHostFrame.ActualHeight),
                96.0,
                96.0,
                PixelFormats.Pbgra32);
            image.Render(PageHostFrame);
            image.Freeze();
            _outgoingSnapshot = image;
        }

        _requestedPage = page;
        _currentKey = key;
        AppState.Instance.LastOpenTab = key;
        PageHostFrame.Navigate(page);
        HighlightActiveNavButton();
        RefreshQuickHeaderAndRail();
    }

    private void PageHostFrame_Navigated(object sender, NavigationEventArgs e)
    {
        if (!ReferenceEquals(e.Content, _requestedPage)) return;

        while (PageHostFrame.CanGoBack)
            PageHostFrame.RemoveBackEntry();

        int direction = _tabOrder.IndexOf(_currentKey) >= _tabOrder.IndexOf(_displayedKey) ? 1 : -1;
        _displayedKey = _currentKey;
        if (_outgoingSnapshot is not { } image || !SystemParameters.ClientAreaAnimation) return;

        OutgoingPage.Source = image;
        OutgoingPage.Visibility = Visibility.Visible;
        double distance = Math.Clamp(PageHostFrame.ActualHeight * 0.06, 22, 46) * direction;
        var duration = new Duration(TimeSpan.FromMilliseconds(210));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        DoubleAnimation Slide(double from, double to) => new(from, to, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };

        var fadeOut = new DoubleAnimation(1, 0, duration) { FillBehavior = FillBehavior.Stop };
        fadeOut.Completed += (_, _) =>
        {
            if (ReferenceEquals(OutgoingPage.Source, image)) ClearOutgoingPage();
        };
        OutgoingPage.BeginAnimation(OpacityProperty, fadeOut);
        OutgoingSlide.BeginAnimation(TranslateTransform.YProperty, Slide(0, -distance));
        PageHostFrame.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { FillBehavior = FillBehavior.Stop });
        PageSlideTransform.BeginAnimation(TranslateTransform.YProperty, Slide(distance, 0));
    }

    private void ClearOutgoingPage()
    {
        OutgoingPage.Visibility = Visibility.Collapsed;
        OutgoingPage.Source = null;
        _outgoingSnapshot = null;
    }

    private void ResetTransition()
    {
        ClearOutgoingPage();
        OutgoingPage.BeginAnimation(OpacityProperty, null);
        OutgoingSlide.BeginAnimation(TranslateTransform.YProperty, null);
        PageHostFrame.BeginAnimation(OpacityProperty, null);
        PageSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
    }

    private void NavButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string key)
        {
            NavigateTo(key);
        }
    }

    private void HighlightActiveNavButton()
    {
        var activeBg = System.Windows.Application.Current?.TryFindResource("VivoNavActiveBgBrush") as System.Windows.Media.Brush;
        var activeStripe = System.Windows.Application.Current?.TryFindResource("VivoNavActiveBorderBrush") as System.Windows.Media.Brush;
        var activeFg = System.Windows.Application.Current?.TryFindResource("VivoNavActiveTextBrush") as System.Windows.Media.Brush;
        var inactiveFg = System.Windows.Application.Current?.TryFindResource("VivoSecondaryTextBrush") as System.Windows.Media.Brush;

        foreach (var child in _navButtons)
        {
            bool isActive = string.Equals(child.Tag as string, _currentKey, StringComparison.OrdinalIgnoreCase);
            child.Background = isActive && activeBg is not null ? activeBg : System.Windows.Media.Brushes.Transparent;
            child.BorderBrush = isActive && activeStripe is not null ? activeStripe : System.Windows.Media.Brushes.Transparent;
            child.Foreground = isActive && activeFg is not null ? activeFg : (inactiveFg ?? System.Windows.Media.Brushes.Gray);
            child.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        RefreshSidebarCollapseVisual();
    }

    private void RefreshSidebarCollapseVisual()
    {
        LeftSidebarBorder.Width = _sidebarCollapsed ? 62 : 208;
        var labelVis = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;

        SidebarMenuTitle.Visibility = labelVis;
        SidebarCollapseBtn.HorizontalAlignment = _sidebarCollapsed
            ? System.Windows.HorizontalAlignment.Center
            : System.Windows.HorizontalAlignment.Right;
        CatGeneralLabel.Visibility = labelVis;
        CatHardwareLabel.Visibility = labelVis;
        CatExperienceLabel.Visibility = labelVis;

        foreach (var btn in _navButtons)
        {
            btn.Padding = _sidebarCollapsed ? new Thickness(6, 9, 6, 9) : new Thickness(8, 8, 8, 8);
            foreach (var tb in FindVisualChildrenByTag<System.Windows.Controls.TextBlock>(btn, "NavLabel"))
                tb.Visibility = labelVis;
        }
    }

    private static IEnumerable<T> FindVisualChildrenByTag<T>(DependencyObject root, string tag) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed && string.Equals(typed.Tag as string, tag, StringComparison.Ordinal))
                yield return typed;
            foreach (var nested in FindVisualChildrenByTag<T>(child, tag))
                yield return nested;
        }
    }

    private void ApplyResponsiveRightRail()
    {
        double width = ActualWidth > 100 ? ActualWidth : Width;
        bool shouldShow = _rightRailUserOverride ?? (width >= 1180);
        SetRightRailVisible(shouldShow);
    }

    private void SetRightRailVisible(bool show)
    {
        RightLiveRail.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        var activeBg = System.Windows.Application.Current?.TryFindResource("VivoNavActiveBgBrush") as System.Windows.Media.Brush;
        var surfBg = System.Windows.Application.Current?.TryFindResource("VivoSurfaceBrush") as System.Windows.Media.Brush;
        TitleRightRailBtn.Background = show && activeBg is not null ? activeBg : (surfBg ?? System.Windows.Media.Brushes.Transparent);
        TitleRightRailLabel.Text = show ? "Ocultar painel" : "Painel ao vivo";
        RightRailVisibilityChanged?.Invoke(this, show);
    }

    private void ToggleRightRail_Click(object sender, RoutedEventArgs e)
    {
        bool currentlyOpen = RightLiveRail.Visibility == Visibility.Visible;
        _rightRailUserOverride = !currentlyOpen;
        SetRightRailVisible(!currentlyOpen);
    }

    private void CloseRightRail_Click(object sender, RoutedEventArgs e)
    {
        _rightRailUserOverride = false;
        SetRightRailVisible(false);
    }

    private void QuickThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        bool currentlyLight = IsEffectiveLightTheme();
        string next = currentlyLight ? "Dark" : "Light";
        AppState.Instance.SetThemeMode(next, persist: true);
    }

    private static bool IsEffectiveLightTheme()
    {
        string mode = AppState.Instance.CurrentThemeMode;
        if (string.Equals(mode, "Light", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(mode, "Dark", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v != 0;
        }
        catch { }
        return false;
    }

    private void RefreshThemeToggleVisual()
    {
        bool light = IsEffectiveLightTheme();
        TitleThemeSunIcon.Visibility = light ? Visibility.Collapsed : Visibility.Visible;
        TitleThemeMoonIcon.Visibility = light ? Visibility.Visible : Visibility.Collapsed;
        TitleThemeLabel.Text = light ? "Escuro" : "Claro";
    }

    private void OnTelemetrySnapshotUpdated(TelemetrySnapshot snap)
    {
        if (!IsVisible) return;
        RunSafe(() => UpdateLiveTelemetryDisplays(snap));
    }

    private void OnActiveGameChanged(GameProfileRule? _)
    {
        if (IsVisible) RunSafe(RefreshQuickHeaderAndRail);
    }

    private void OnPresentationStateChanged(bool _)
    {
        if (IsVisible) RunSafe(RefreshQuickHeaderAndRail);
    }

    private void OnOverlayStateChanged(bool _)
    {
        if (IsVisible) RunSafe(RefreshQuickHeaderAndRail);
    }

    private void OnExternalMonitorChanged(string _)
    {
        if (IsVisible) RunSafe(RefreshQuickHeaderAndRail);
    }

    private void RefreshQuickHeaderAndRail()
    {
        bool exclusivePref = AppState.Instance.IsExclusiveModeActive;
        int installedAsus = AppState.Instance.AsusServices.CountInstalledMyAsusServices();
        int runningAsus = AppState.Instance.AsusServices.CountRunningMyAsusServices();
        bool exclusive = exclusivePref && (installedAsus == 0 || runningAsus == 0);

        if (exclusive)
        {
            RailControlText.Text = "Controle Completo";
            RailControlDot.Fill = DotGreenBrush;
        }
        else if (exclusivePref && runningAsus > 0)
        {
            RailControlText.Text = $"Parcial ({runningAsus} ASUS ativo)";
            RailControlDot.Fill = DotYellowBrush;
        }
        else
        {
            RailControlText.Text = "Modo Seguro";
            RailControlDot.Fill = DotBlueBrush;
        }

        var rule = AppState.Instance.GameWatcher.ActiveRule;
        RailGameBadge.Visibility = rule is not null ? Visibility.Visible : Visibility.Collapsed;
        if (rule is not null)
            RailGameText.Text = $"Jogo: {rule.Name}";

        RailMonitorBadge.Visibility = AppState.Instance.ExternalMonitor.IsProtectionActive
            ? Visibility.Visible
            : Visibility.Collapsed;

        bool presActive = AppState.Instance.PresentationMode.IsActive;
        RailPresentationBtn.Content = presActive ? "Desativar" : "Ativar";
        RailPresentationBtn.Appearance = presActive ? ControlAppearance.Primary : ControlAppearance.Secondary;
        RailPresentationSubText.Text = presActive ? "Economia máxima ativa" : "Desativado";

        bool ovActive = AppState.Instance.MetricsOverlay.IsEnabled;
        RailOverlayBtn.Content = ovActive ? "Desligar" : "Ativar";
        RailOverlayBtn.Appearance = ovActive ? ControlAppearance.Primary : ControlAppearance.Secondary;
        RailOverlaySubText.Text = ovActive ? "Visível nos jogos" : "Desligado";

        bool hasAppUpdate = UpdateCheckService.LastResult?.UpdateAvailable == true;
        bool hasDrvUpdate = (AppState.Instance.AsusDriverUpdates.LastResult?.UpdateCount ?? 0) > 0;
        UpdatesBadgeDot.Visibility = (hasAppUpdate || hasDrvUpdate) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateLiveTelemetryDisplays(TelemetrySnapshot s)
    {
        string tempShort = s.CpuTempC is double t ? $"{t:F0} °C" : "-- °C";
        string rpmShort = s.CpuFanRpm is int r ? $"{r} RPM" : "-- RPM";
        string batShort = s.BatteryPct is int bp ? $"{bp}%" : "--%";

        TitleTelemetryText.Text = $"{tempShort} • {rpmShort} • {batShort}";
        TitleTelDot.Fill = (s.CpuTempC ?? 0) switch
        {
            >= 85 => DotRedBrush,
            >= 75 => DotOrangeBrush,
            _ => DotGreenBrush
        };

        RailPowerText.Text = s.BatteryPowerOnline ? "Na tomada" : "Na bateria";
        RailPowerDot.Fill = s.BatteryPowerOnline ? DotGreenBrush : DotYellowBrush;

        RailTempText.Text = s.CpuTempC is double tv ? $"{tv:F1} °C" : "-- °C";
        RailTempBar.Value = Math.Clamp(s.CpuTempC ?? 40, 25, 95);
        RailTempBar.Foreground = (s.CpuTempC ?? 0) switch
        {
            >= 85 => DotRedBrush,
            >= 75 => DotOrangeBrush,
            _ => DotBlueBrush
        };

        RailFanText.Text = rpmShort;
        RailFanModeSubText.Text = s.AcpiFanMode is int fm ? AtkAcpiService.FanModeName(fm) : "--";
        RailFanWhisperBtn.Appearance = s.AcpiFanMode == 1 ? ControlAppearance.Primary : ControlAppearance.Secondary;
        RailFanStdBtn.Appearance = s.AcpiFanMode == 0 ? ControlAppearance.Primary : ControlAppearance.Secondary;
        RailFanPerfBtn.Appearance = s.AcpiFanMode == 2 ? ControlAppearance.Primary : ControlAppearance.Secondary;

        RailCpuText.Text = s.CpuUsagePct is double u ? $"{u:F0}%" : "--%";
        RailCpuFreqText.Text = s.CpuFreqMhz is double f ? $"{f:F0} MHz" : "-- MHz";

        RailBatText.Text = batShort;
        if (Math.Abs(s.BatteryRateW) > 0.05)
            RailBatRateText.Text = $"{s.BatteryRateW:+0.0;-0.0} W";
        else
            RailBatRateText.Text = s.BatteryPowerOnline ? "Na tomada" : "Em descarga";
    }

    private void RailControlBadge_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        NavigateTo("Home");
    }

    public void RefreshControlStatusFromChild() => RefreshQuickHeaderAndRail();

    private void RailFanWhisper_Click(object sender, RoutedEventArgs e) => SetFanModeFromRail(1);
    private void RailFanStd_Click(object sender, RoutedEventArgs e) => SetFanModeFromRail(0);
    private void RailFanPerf_Click(object sender, RoutedEventArgs e) => SetFanModeFromRail(2);

    private void SetFanModeFromRail(int mode)
    {
        if (!AppState.Instance.IsExclusiveModeActive)
        {
            RailStatusText.Text = "Ative o Controle Completo na tela Início para trocar a ventoinha.";
            return;
        }
        var res = AppState.Instance.AtkAcpi.SetFanMode(mode);
        RailStatusText.Text = res.Message;
    }

    private void RailPresentation_Click(object sender, RoutedEventArgs e)
    {
        var res = AppState.Instance.PresentationMode.Toggle();
        RailStatusText.Text = res.Message;
        RefreshQuickHeaderAndRail();
    }

    private void RailOverlay_Click(object sender, RoutedEventArgs e)
    {
        var res = AppState.Instance.MetricsOverlay.SetEnabled(!AppState.Instance.MetricsOverlay.IsEnabled);
        RailStatusText.Text = res.Message;
        RefreshQuickHeaderAndRail();
    }

    private void OnThemeChanged(string _) => RunSafe(() =>
    {
        HighlightActiveNavButton();
        RefreshThemeToggleVisual();
        SetRightRailVisible(RightLiveRail.Visibility == Visibility.Visible);
    });

    private void OnTechnicalDetailsChanged(bool tech) => RunSafe(() => UpdateWindowTitle(tech));

    private void RunSafe(System.Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;
        Dispatcher.BeginInvoke(action);
    }

    private void UpdateWindowTitle(bool tech)
    {
        var hw = AppState.Instance.Hardware;
        string ver = UpdateCheckService.GetCurrentVersion();
        string title = tech && !string.IsNullOrWhiteSpace(hw.BiosVersion)
            ? $"VivoWave {ver} — {hw.ShortSubtitle} (BIOS {hw.BiosVersion})"
            : $"VivoWave {ver} — {hw.ShortSubtitle}";
        Title = title;
        RootTitleBar.Title = title;
    }

    public void RestoreFromTray()
    {
        if (!IsVisible) Show();
        WindowState = System.Windows.WindowState.Maximized;
        Activate();

        if (!AppState.Instance.SupabaseTelemetry.HasAcceptedCurrentTerms)
        {
            var termsWin = new TermsPrivacyWindow(reviewOnly: false, persistOnAccept: true) { Owner = this };
            if (termsWin.ShowDialog() != true)
                ForceExit(shutdownApp: true);
        }
    }

    public void RequestUserExit()
    {
        if (AppState.Instance.AsusServices.HasPausedMyAsusServices())
        {
            var dlg = new ExitRestoreAsusDialog
            {
                Owner = IsVisible ? this : null,
                WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
            };
            if (dlg.ShowDialog() != true)
                return;

            var restoreRes = AppState.Instance.DeactivateExclusiveMode();
            if (AppState.Instance.SupabaseTelemetry.CanSend)
            {
                try
                {
                    Task.Run(() => AppState.Instance.SupabaseTelemetry.SendEventAsync(
                        "asus_services_restored_on_exit",
                        new Dictionary<string, object?> { ["success"] = restoreRes.Success }))
                        .Wait(TimeSpan.FromMilliseconds(1400));
                }
                catch { }
            }
        }

        ForceExit(shutdownApp: true);
    }

    public void ForceExit(bool shutdownApp = true)
    {
        _explicitExit = true;
        _shutdownOnClose = shutdownApp;
        Close();
        if (shutdownApp)
            System.Windows.Application.Current.Shutdown();
    }

    protected override void OnClosed(EventArgs e)
    {
        AppState.Instance.TechnicalDetailsChanged -= OnTechnicalDetailsChanged;
        AppState.Instance.ThemeChanged -= OnThemeChanged;
        AppState.Instance.Telemetry.SnapshotUpdated -= OnTelemetrySnapshotUpdated;
        AppState.Instance.GameWatcher.ActiveGameChanged -= OnActiveGameChanged;
        AppState.Instance.PresentationMode.StateChanged -= OnPresentationStateChanged;
        AppState.Instance.MetricsOverlay.OverlayStateChanged -= OnOverlayStateChanged;
        AppState.Instance.ExternalMonitor.StatusChanged -= OnExternalMonitorChanged;

        ResetTransition();
        try
        {
            PageHostFrame.Content = null;
            while (PageHostFrame.CanGoBack)
                PageHostFrame.RemoveBackEntry();
        }
        catch { }

        _requestedPage = null;
        _navButtons.Clear();
        EcoQoSService.ClearIconCache();

        var app = System.Windows.Application.Current;
        if (app is not null && ReferenceEquals(app.MainWindow, this))
            app.MainWindow = null;

        base.OnClosed(e);

        if (_closingToTray)
        {
            MemoryHelper.TrimWorkingSet(compactManagedHeap: true, delayMs: 250);
            MemoryHelper.TrimWorkingSet(compactManagedHeap: true, delayMs: 1400);
        }
        else if (_shutdownOnClose && app is not null)
        {
            app.Shutdown();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_explicitExit && AppState.Instance.Config.Current.MinimizeToTrayOnClose)
        {
            _closingToTray = true;
            AppState.Instance.LastOpenTab = _currentKey;
            e.Cancel = false;
            return;
        }
        if (!_explicitExit && AppState.Instance.AsusServices.HasPausedMyAsusServices())
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(RequestUserExit);
            return;
        }
        if (!_explicitExit)
            _shutdownOnClose = true;
        base.OnClosing(e);
    }
}
