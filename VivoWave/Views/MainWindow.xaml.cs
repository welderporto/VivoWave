using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using VivoWave.Services;
using VivoWave.Views.Pages;
using Wpf.Ui.Controls;

namespace VivoWave.Views;

public partial class MainWindow : FluentWindow
{
    private readonly Dictionary<string, System.Windows.Controls.Page> _pages = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _tabOrder;
    private string _currentKey = "Home";
    private string _displayedKey = "Home";
    private System.Windows.Controls.Page? _requestedPage;
    private BitmapSource? _outgoingSnapshot;
    private bool _explicitExit;

    public MainWindow()
    {
        InitializeComponent();
        _tabOrder = TopNavPanel.Children.OfType<System.Windows.Controls.Button>().Select(button => (string)button.Tag).ToList();
        UpdateWindowTitle(AppState.Instance.ShowTechnicalDetails);

        Loaded += (_, _) =>
        {
            if (IsVisible)
                WindowState = System.Windows.WindowState.Maximized;
            ExecuteStartupPendingActionIfElevated();
            string startTab = AppState.Instance.StartupOpenTab ?? _currentKey;
            AppState.Instance.StartupOpenTab = null;
            NavigateTo(startTab);
        };

        AppState.Instance.TechnicalDetailsChanged += OnTechnicalDetailsChanged;
        AppState.Instance.ThemeChanged += OnThemeChanged;
        AppState.Instance.ReplayOnboardingRequested += OnReplayOnboardingRequested;

        AppState.Instance.Tray.ShowWindowRequested += OnShowWindowRequested;
        AppState.Instance.Tray.NavigateRequested += OnTrayNavigateRequested;
        AppState.Instance.SplendidAndHotkeys.RequestOpenWindow += OnShowWindowRequested;
        AppState.Instance.Tray.ExitRequested += OnTrayExitRequested;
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
        if (!_pages.TryGetValue(key, out var page))
        {
            page = key switch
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
            _pages[key] = page;
        }

        if (ReferenceEquals(_requestedPage, page)) return;

        ResetTransition();
        if (SystemParameters.ClientAreaAnimation && IsVisible && PageHostFrame.Content is not null &&
            PageHostFrame.ActualWidth >= 1 && PageHostFrame.ActualHeight >= 1)
        {
            var dpi = VisualTreeHelper.GetDpi(PageHostFrame);
            var image = new RenderTargetBitmap((int)Math.Ceiling(PageHostFrame.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(PageHostFrame.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            image.Render(PageHostFrame);
            image.Freeze();
            _outgoingSnapshot = image;
        }
        _requestedPage = page;
        _currentKey = key;
        PageHostFrame.Navigate(page);
        HighlightActiveNavButton();
    }

    private void PageHostFrame_Navigated(object sender, NavigationEventArgs e)
    {
        if (!ReferenceEquals(e.Content, _requestedPage)) return;

        int direction = _tabOrder.IndexOf(_currentKey) >= _tabOrder.IndexOf(_displayedKey) ? 1 : -1;
        _displayedKey = _currentKey;
        if (_outgoingSnapshot is not { } image || !SystemParameters.ClientAreaAnimation) return;

        OutgoingPage.Source = image;
        OutgoingPage.Visibility = Visibility.Visible;
        double distance = Math.Clamp(PageHostFrame.ActualWidth * 0.15, 48, 150) * direction;
        var duration = new Duration(TimeSpan.FromMilliseconds(230));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        DoubleAnimation Slide(double from, double to) => new(from, to, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };

        var fadeOut = new DoubleAnimation(1, 0, duration) { FillBehavior = FillBehavior.Stop };
        fadeOut.Completed += (_, _) =>
        {
            if (ReferenceEquals(OutgoingPage.Source, image)) ClearOutgoingPage();
        };
        OutgoingPage.BeginAnimation(OpacityProperty, fadeOut);
        OutgoingSlide.BeginAnimation(TranslateTransform.XProperty, Slide(0, -distance));
        PageHostFrame.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { FillBehavior = FillBehavior.Stop });
        PageSlideTransform.BeginAnimation(TranslateTransform.XProperty, Slide(distance, 0));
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
        OutgoingSlide.BeginAnimation(TranslateTransform.XProperty, null);
        PageHostFrame.BeginAnimation(OpacityProperty, null);
        PageSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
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
        var activeBorder = System.Windows.Application.Current?.TryFindResource("VivoNavActiveBorderBrush") as System.Windows.Media.Brush;
        var activeFg = System.Windows.Application.Current?.TryFindResource("VivoNavActiveTextBrush") as System.Windows.Media.Brush;
        var inactiveFg = System.Windows.Application.Current?.TryFindResource("VivoSecondaryTextBrush") as System.Windows.Media.Brush;

        foreach (var child in TopNavPanel.Children.OfType<System.Windows.Controls.Button>())
        {
            bool isActive = string.Equals(child.Tag as string, _currentKey, StringComparison.OrdinalIgnoreCase);
            child.Background = isActive && activeBg is not null ? activeBg : System.Windows.Media.Brushes.Transparent;
            child.BorderBrush = isActive && activeBorder is not null ? activeBorder : System.Windows.Media.Brushes.Transparent;
            child.Foreground = isActive && activeFg is not null ? activeFg : (inactiveFg ?? System.Windows.Media.Brushes.Gray);
            child.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void OnThemeChanged(string _) => RunSafe(HighlightActiveNavButton);
    private void OnTechnicalDetailsChanged(bool tech) => RunSafe(() => UpdateWindowTitle(tech));

    private void OnReplayOnboardingRequested()
    {
        RunSafe(() =>
        {
            var intro = new OnboardingWindow(persistOnFinish: true) { Owner = this };
            intro.ShowDialog();
        });
    }

    private void OnShowWindowRequested() => RunSafe(RestoreFromTray);
    private void OnTrayNavigateRequested(string page) => RunSafe(() =>
    {
        RestoreFromTray();
        NavigateTo(page);
    });
    private void OnTrayExitRequested() => RunSafe(RequestUserExit);

    private void RunSafe(System.Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;
        Dispatcher.BeginInvoke(action);
    }

    private void UpdateWindowTitle(bool tech)
    {
        var hw = AppState.Instance.Hardware;
        string title = tech && !string.IsNullOrWhiteSpace(hw.BiosVersion)
            ? $"VivoWave — {hw.ShortSubtitle} (BIOS {hw.BiosVersion})"
            : $"VivoWave — {hw.ShortSubtitle}";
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
        Close();
        if (shutdownApp)
            System.Windows.Application.Current.Shutdown();
    }

    protected override void OnClosed(EventArgs e)
    {
        AppState.Instance.TechnicalDetailsChanged -= OnTechnicalDetailsChanged;
        AppState.Instance.ThemeChanged -= OnThemeChanged;
        AppState.Instance.ReplayOnboardingRequested -= OnReplayOnboardingRequested;
        AppState.Instance.Tray.ShowWindowRequested -= OnShowWindowRequested;
        AppState.Instance.Tray.NavigateRequested -= OnTrayNavigateRequested;
        AppState.Instance.SplendidAndHotkeys.RequestOpenWindow -= OnShowWindowRequested;
        AppState.Instance.Tray.ExitRequested -= OnTrayExitRequested;
        base.OnClosed(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_explicitExit && AppState.Instance.Config.Current.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            MemoryHelper.TrimWorkingSet();
            return;
        }
        if (!_explicitExit && AppState.Instance.AsusServices.HasPausedMyAsusServices())
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(RequestUserExit);
            return;
        }
        base.OnClosing(e);
    }
}
