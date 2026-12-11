using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VivoWave.Services;
using VivoWave.Views;
using VivoWave.Views.Pages;
using Wpf.Ui.Appearance;

namespace VivoWave;

public partial class App : System.Windows.Application
{
    public const string SingleInstanceMutexName = @"Local\VivoWave_SingleInstance";
    public const string ShowWindowEventName = @"Local\VivoWave_ShowWindow";
    public const string ExitAppEventName = @"Local\VivoWave_ExitApp";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _exitEvent;
    private RegisteredWaitHandle? _showWaitReg;
    private RegisteredWaitHandle? _exitWaitReg;

    protected override void OnStartup(StartupEventArgs e)
    {
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        base.OnStartup(e);

        if (e.Args.Any(a => string.Equals(a, "--verify-readonly", StringComparison.OrdinalIgnoreCase)))
        {
            int code = AppState.Instance.RunReadOnlyVerification();
            Shutdown(code);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--self-test-ui", StringComparison.OrdinalIgnoreCase)))
        {
            int code = RunUiSelfTest();
            Shutdown(code);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--benchmark-ram", StringComparison.OrdinalIgnoreCase)))
        {
            int code = RunRamBenchmark();
            Shutdown(code);
            return;
        }

        string? captureArg = e.Args.FirstOrDefault(a => a.StartsWith("--capture-screenshots=", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(captureArg))
        {
            string outDir = captureArg["--capture-screenshots=".Length..].Trim('"');
            int code = CaptureAllScreenshots(outDir);
            Shutdown(code);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--exit-running", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(ExitAppEventName, out var ev))
                {
                    using (ev) ev.Set();
                    Thread.Sleep(300);
                }
            }
            catch { }
            Shutdown(0);
            return;
        }

        bool elevating = e.Args.Any(a => string.Equals(a, "--elevating", StringComparison.OrdinalIgnoreCase));
        bool createdNew;
        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out createdNew);

        if (!createdNew)
        {
            if (elevating)
            {
                // Aguarda até 5s pela instância anterior encerrar durante elevação UAC
                try { _ownsMutex = _singleInstanceMutex.WaitOne(5000); }
                catch (AbandonedMutexException) { _ownsMutex = true; }
            }

            if (!elevating && !_ownsMutex)
            {
                bool signaled = false;
                try
                {
                    if (EventWaitHandle.TryOpenExisting(ShowWindowEventName, out var showEv))
                    {
                        using (showEv) signaled = showEv.Set();
                    }
                }
                catch { }

                if (!signaled)
                {
                    System.Windows.MessageBox.Show(
                        "O VivoWave já está em execução na bandeja do sistema.",
                        "VivoWave",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }

                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
                Shutdown(0);
                return;
            }
        }
        else
        {
            _ownsMutex = true;
        }

        foreach (var arg in e.Args)
        {
            if (arg.StartsWith("--pending-action=", StringComparison.OrdinalIgnoreCase))
                AppState.Instance.StartupPendingAction = arg["--pending-action=".Length..].Trim();
            else if (arg.StartsWith("--open-tab=", StringComparison.OrdinalIgnoreCase))
                AppState.Instance.StartupOpenTab = arg["--open-tab=".Length..].Trim();
        }

        if (!AsusServicesManager.IsAdministrator())
        {
            bool restarted = AsusServicesManager.RestartAsAdministrator(
                AppState.Instance.StartupPendingAction,
                AppState.Instance.StartupOpenTab);
            if (!restarted)
            {
                System.Windows.MessageBox.Show(
                    "O VivoWave precisa ser executado como Administrador para controlar sensores, ventoinha, energia e serviços ASUS.",
                    "Permissão de Administrador Obrigatória — VivoWave",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            Shutdown(0);
            return;
        }

        RegisterGlobalErrorHandlers();
        AppState.Instance.ApplyConfiguredTheme();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        bool minimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        if (!minimized)
        {
            if (EnforceLatestVersionBlocking(onlineTimeoutMs: 4000))
            {
                Shutdown(0);
                return;
            }
        }
        else if (UpdateCheckService.CheckCachedRequirement(AppState.Instance.Config.Current) is { UpdateAvailable: true } cachedReq)
        {
            ShowForceUpdateAndExit(cachedReq);
            return;
        }

        AppState.Instance.InitializeForGui();
        WireGlobalUiEvents();
        StartIpcListeners();
        StartMandatoryUpdateWatchdog(minimized);
        MemoryHelper.StartIdleTrayWatchdog(() => MainWindow is null && !AppState.Instance.MetricsOverlay.IsWindowVisible);

        if (!minimized)
        {
            if (!AppState.Instance.SupabaseTelemetry.HasAcceptedCurrentTerms)
            {
                var termsWin = new TermsPrivacyWindow(reviewOnly: false, persistOnAccept: true);
                if (termsWin.ShowDialog() != true)
                {
                    Shutdown(0);
                    return;
                }
            }

            if (!AppState.Instance.Config.Current.OnboardingCompleted)
            {
                var intro = new OnboardingWindow(persistOnFinish: true);
                intro.ShowDialog();
            }

            ShowOrRestoreMainWindow(AppState.Instance.StartupOpenTab);
            AppState.Instance.StartupOpenTab = null;
        }
        else
        {
            MemoryHelper.TrimWorkingSet(compactManagedHeap: true, delayMs: 2500);
        }
    }

    private void WireGlobalUiEvents()
    {
        AppState.Instance.Tray.ShowWindowRequested += () => Dispatcher.BeginInvoke(() => ShowOrRestoreMainWindow());
        AppState.Instance.Tray.NavigateRequested += page => Dispatcher.BeginInvoke(() => ShowOrRestoreMainWindow(page));
        AppState.Instance.SplendidAndHotkeys.RequestOpenWindow += () => Dispatcher.BeginInvoke(() => ShowOrRestoreMainWindow());
        AppState.Instance.Tray.ExitRequested += () => Dispatcher.BeginInvoke(HandleTrayExitRequested);
        AppState.Instance.ReplayOnboardingRequested += () => Dispatcher.BeginInvoke(() =>
        {
            var intro = new OnboardingWindow(persistOnFinish: true) { Owner = MainWindow };
            intro.ShowDialog();
        });
    }

    public void ShowOrRestoreMainWindow(string? openTab = null)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        if (MainWindow is not MainWindow mw)
        {
            if (!string.IsNullOrWhiteSpace(openTab))
                AppState.Instance.StartupOpenTab = openTab;
            else if (!string.IsNullOrWhiteSpace(AppState.Instance.LastOpenTab))
                AppState.Instance.StartupOpenTab = AppState.Instance.LastOpenTab;

            mw = new MainWindow();
            MainWindow = mw;
            mw.Show();
            mw.RestoreFromTray();
            return;
        }

        mw.RestoreFromTray();
        if (!string.IsNullOrWhiteSpace(openTab))
            mw.NavigateTo(openTab);
    }

    private void HandleTrayExitRequested()
    {
        if (MainWindow is MainWindow mw)
        {
            mw.RequestUserExit();
            return;
        }

        if (AppState.Instance.AsusServices.HasPausedMyAsusServices())
        {
            var dlg = new ExitRestoreAsusDialog
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen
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

        Shutdown(0);
    }

    private static bool EnforceLatestVersionBlocking(int onlineTimeoutMs)
    {
        try
        {
            UpdateCheckResult? req = null;
            try
            {
                var task = Task.Run(async () =>
                {
                    using var cts = new CancellationTokenSource(onlineTimeoutMs);
                    return await UpdateCheckService.CheckLatestAsync(cts.Token).ConfigureAwait(false);
                });

                if (task.Wait(onlineTimeoutMs + 300))
                {
                    var res = task.Result;
                    if (res.Success)
                    {
                        if (res.UpdateAvailable)
                        {
                            PersistMandatoryUpdateInfo(res);
                            req = res;
                        }
                        else
                        {
                            ClearStaleUpdateCache();
                            return false;
                        }
                    }
                }
            }
            catch { }

            req ??= UpdateCheckService.CheckCachedRequirement(AppState.Instance.Config.Current);
            if (req is { UpdateAvailable: true })
            {
                var dlg = new ForceUpdateWindow(req);
                dlg.ShowDialog();
                return true;
            }
        }
        catch { }
        return false;
    }

    private static void PersistMandatoryUpdateInfo(UpdateCheckResult res)
    {
        try
        {
            AppState.Instance.Config.Update(c =>
            {
                c.LastKnownLatestVersion = res.LatestVersion;
                c.LastKnownReleaseUrl = res.ReleaseUrl;
                c.LastKnownSetupUrl = res.SetupDownloadUrl ?? string.Empty;
            });
        }
        catch { }
    }

    private static void ClearStaleUpdateCache()
    {
        try
        {
            var cfg = AppState.Instance.Config.Current;
            if (!string.IsNullOrWhiteSpace(cfg.LastKnownLatestVersion) ||
                !string.IsNullOrWhiteSpace(cfg.LastKnownReleaseUrl) ||
                !string.IsNullOrWhiteSpace(cfg.LastKnownSetupUrl))
            {
                AppState.Instance.Config.Update(c =>
                {
                    c.LastKnownLatestVersion = string.Empty;
                    c.LastKnownReleaseUrl = string.Empty;
                    c.LastKnownSetupUrl = string.Empty;
                });
            }
        }
        catch { }
    }

    private void ShowForceUpdateAndExit(UpdateCheckResult req)
    {
        try
        {
            PersistMandatoryUpdateInfo(req);
            var dlg = new ForceUpdateWindow(req);
            dlg.ShowDialog();
        }
        finally
        {
            Shutdown(0);
        }
    }

    private DispatcherTimer? _mandatoryUpdateTimer;

    private void StartMandatoryUpdateWatchdog(bool startedMinimized)
    {
        _mandatoryUpdateTimer = new DispatcherTimer
        {
            Interval = startedMinimized ? TimeSpan.FromSeconds(20) : TimeSpan.FromHours(4)
        };
        _mandatoryUpdateTimer.Tick += async (_, _) =>
        {
            _mandatoryUpdateTimer!.Interval = TimeSpan.FromHours(4);
            try
            {
                var res = await UpdateCheckService.CheckLatestAsync();
                if (res.Success && res.UpdateAvailable)
                {
                    _mandatoryUpdateTimer.Stop();
                    PersistMandatoryUpdateInfo(res);
                    if (MainWindow is MainWindow openMw && openMw.IsVisible)
                        openMw.Hide();
                    var dlg = new ForceUpdateWindow(res);
                    dlg.ShowDialog();
                    if (MainWindow is MainWindow mwToClose)
                        mwToClose.ForceExit(shutdownApp: true);
                    else
                        Shutdown(0);
                }
                else if (res.Success && !res.UpdateAvailable)
                {
                    ClearStaleUpdateCache();
                }
            }
            catch { }
        };
        _mandatoryUpdateTimer.Start();
    }

    private void RegisterGlobalErrorHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                _ = AppState.Instance.SupabaseTelemetry.SendErrorAsync("ui_dispatcher", args.Exception, "error");
            }
            catch { }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                try
                {
                    Task.Run(() => AppState.Instance.SupabaseTelemetry.SendErrorAsync("app_domain", ex, "fatal"))
                        .Wait(TimeSpan.FromMilliseconds(1200));
                }
                catch { }
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            try
            {
                _ = AppState.Instance.SupabaseTelemetry.SendErrorAsync("task_scheduler", args.Exception, "warning");
                args.SetObserved();
            }
            catch { }
        };
    }

    private static EventWaitHandle CreateUserAccessibleEvent(string name)
    {
        try
        {
            var sid = WindowsIdentity.GetCurrent().User;
            if (sid is not null)
            {
                var security = new EventWaitHandleSecurity();
                security.AddAccessRule(new EventWaitHandleAccessRule(
                    sid,
                    EventWaitHandleRights.FullControl,
                    AccessControlType.Allow));
                return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out _, security);
            }
        }
        catch { }
        return new EventWaitHandle(false, EventResetMode.AutoReset, name);
    }

    private void StartIpcListeners()
    {
        try
        {
            _showEvent = CreateUserAccessibleEvent(ShowWindowEventName);
            _exitEvent = CreateUserAccessibleEvent(ExitAppEventName);

            _showWaitReg = ThreadPool.RegisterWaitForSingleObject(
                _showEvent,
                static (state, timedOut) =>
                {
                    if (!timedOut && state is App app && !app.Dispatcher.HasShutdownStarted)
                        app.Dispatcher.BeginInvoke(() => app.ShowOrRestoreMainWindow());
                },
                this,
                Timeout.Infinite,
                executeOnlyOnce: false);

            _exitWaitReg = ThreadPool.RegisterWaitForSingleObject(
                _exitEvent,
                static (state, timedOut) =>
                {
                    if (!timedOut && state is App app && !app.Dispatcher.HasShutdownStarted)
                    {
                        app.Dispatcher.BeginInvoke(() =>
                        {
                            if (app.MainWindow is MainWindow mw)
                                mw.ForceExit(shutdownApp: true);
                            else
                                app.Shutdown(0);
                        });
                    }
                },
                this,
                Timeout.Infinite,
                executeOnlyOnce: true);
        }
        catch { }
    }

    private int RunUiSelfTest()
    {
        try
        {
            AppState.Instance.SuppressAutoUpdateCheck = true;
            AppState.Instance.ApplyConfiguredTheme();

            // Instancia introdução + janela principal + todas as 12 páginas em memória (sem gravar config)
            var intro = new OnboardingWindow(persistOnFinish: false);
            intro.Close();

            var mainWin = new MainWindow();
            string[] tabKeys = { "Home", "Performance", "ApuTuning", "Cooling", "Battery", "Games", "History", "DisplayInput", "Peripherals", "Processes", "Updates", "System" };

            // Testa Dark, Light e alternância de detalhes técnicos em todas as abas
            foreach (var theme in new[] { "Dark", "Light" })
            {
                AppState.Instance.SetThemeMode(theme, persist: false);
                foreach (var key in tabKeys)
                    mainWin.NavigateTo(key);
            }

            AppState.Instance.SetShowTechnicalDetails(true, persist: false);
            foreach (var key in tabKeys)
                mainWin.NavigateTo(key);
            AppState.Instance.SetShowTechnicalDetails(false, persist: false);
            AppState.Instance.ApplyConfiguredTheme();

            var pages = new System.Windows.Controls.Page[]
            {
                new HomePage(),
                new PerformancePage(),
                new ApuTuningPage(),
                new CoolingPage(),
                new BatteryPage(),
                new GamesPage(),
                new HistoryPage(),
                new DisplayInputPage(),
                new PeripheralsPage(),
                new ProcessesPage(),
                new UpdatesPage(),
                new SystemPage()
            };

            foreach (var p in pages)
            {
                p.Measure(new System.Windows.Size(1020, 680));
                p.Arrange(new Rect(0, 0, 1020, 680));
            }

            var hub = new TrayHub(new ConfigService());
            foreach (var theme in new[] { "Dark", "Light" })
            {
                AppState.Instance.SetThemeMode(theme, persist: false);
                hub.Measure(new System.Windows.Size(double.PositiveInfinity, 680));
                hub.Arrange(new Rect(new System.Windows.Point(), hub.DesiredSize));
            }

            var exDlg = new ExclusiveModeDialog();
            foreach (var theme in new[] { "Dark", "Light" })
            {
                AppState.Instance.SetThemeMode(theme, persist: false);
                exDlg.Measure(new System.Windows.Size(540, 600));
                exDlg.Arrange(new Rect(0, 0, 540, exDlg.DesiredSize.Height));
            }
            exDlg.Close();

            var termsDlg = new TermsPrivacyWindow(reviewOnly: false, persistOnAccept: false);
            foreach (var theme in new[] { "Dark", "Light" })
            {
                AppState.Instance.SetThemeMode(theme, persist: false);
                termsDlg.Measure(new System.Windows.Size(680, 590));
                termsDlg.Arrange(new Rect(0, 0, 680, 590));
            }
            termsDlg.Close();

            var exitDlg = new ExitRestoreAsusDialog();
            foreach (var theme in new[] { "Dark", "Light" })
            {
                AppState.Instance.SetThemeMode(theme, persist: false);
                exitDlg.Measure(new System.Windows.Size(520, 420));
                exitDlg.Arrange(new Rect(0, 0, 520, exitDlg.DesiredSize.Height));
            }
            exitDlg.Close();

            var forceUpdDlg = new ForceUpdateWindow(new UpdateCheckResult(
                true, true, "1.0.1", "1.1.0",
                "https://github.com/welderporto/VivoWave/releases/tag/v1.1.0",
                "Atualização obrigatória disponível.",
                "https://github.com/welderporto/VivoWave/releases/download/v1.1.0/VivoWave-Setup-1.1.0.exe"));
            foreach (var theme in new[] { "Dark", "Light" })
            {
                AppState.Instance.SetThemeMode(theme, persist: false);
                forceUpdDlg.Measure(new System.Windows.Size(560, 420));
                forceUpdDlg.Arrange(new Rect(0, 0, 560, forceUpdDlg.DesiredSize.Height));
            }
            forceUpdDlg.Close();

            var overlay = new MetricsOverlayWindow();
            overlay.UpdateMetrics(new MetricsOverlayFrameData(
                "Complete", 144, 98, 6.9, true, 54, 52, 2400, 2100, 22.5, 48.0, 24, 65, 4200, 1850,
                14.2, 32.0, 44, 3.8, 4, 12.5, 420, 64, 80, 0, true,
                true, true, true, true, true, true, true, true, true, true, true, true, true, true));
            overlay.Measure(new System.Windows.Size(double.PositiveInfinity, 140));
            overlay.Arrange(new Rect(new System.Windows.Point(), overlay.DesiredSize));
            overlay.UpdateMetrics(new MetricsOverlayFrameData(
                "Custom", 82, 64, 12.2, false, 73, null, 4800, null, 20.8, null, 18, 5, 2942, null,
                14.6, 15.0, 94, 0.52, 2, 1.4, 120, 18, 60, 0, true,
                true, true, true, true, true, true, true, true, true, true, true, true, true, true));
            overlay.Measure(new System.Windows.Size(double.PositiveInfinity, 140));
            overlay.Arrange(new Rect(new System.Windows.Point(), overlay.DesiredSize));
            overlay.Close();

            mainWin.ForceExit(shutdownApp: false);
            Console.WriteLine($"SELF_TEST_UI_OK (Pages={pages.Length}, Themes=Dark+Light, TrayHub=OK, Onboarding=OK, ExclusiveDialog=OK, TermsPrivacy=OK, ExitRestoreAsus=OK, ForceUpdate=OK, MetricsOverlay=OK)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"SELF_TEST_UI_FAIL: {ex}");
            return 1;
        }
    }

    private static string FormatProcRamLine(string stage)
    {
        using var proc = System.Diagnostics.Process.GetCurrentProcess();
        proc.Refresh();
        double ws = proc.WorkingSet64 / (1024.0 * 1024.0);
        double priv = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
        double heap = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        return $"{stage}: WorkingSetMB={ws:F2} PrivateBytesMB={priv:F2} ManagedHeapMB={heap:F2} Handles={proc.HandleCount} Threads={proc.Threads.Count}";
    }

    private int RunRamBenchmark()
    {
        try
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            AppState.Instance.SuppressAutoUpdateCheck = true;
            AppState.Instance.ApplyConfiguredTheme();
            AppState.Instance.InitializeForGui();
            WireGlobalUiEvents();
            PumpEvents(2500);

            MemoryHelper.TrimWorkingSet(compactManagedHeap: true, delayMs: 0);
            PumpEvents(900);
            Console.WriteLine(FormatProcRamLine("BENCH_TRAY_IDLE"));

            var win = new MainWindow
            {
                WindowState = WindowState.Normal,
                Width = 1320,
                Height = 820,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = 0,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            MainWindow = win;
            win.Show();
            PumpEvents(350);

            string[] tabKeys = { "Home", "Performance", "ApuTuning", "Cooling", "Battery", "Games", "History", "DisplayInput", "Peripherals", "Processes", "Updates", "System" };
            foreach (var key in tabKeys)
            {
                win.NavigateTo(key);
                PumpEvents(180);
            }
            Console.WriteLine(FormatProcRamLine("BENCH_UI_12TABS"));

            win.Close();
            PumpEvents(2100);
            Console.WriteLine(FormatProcRamLine("BENCH_TRAY_HIBERNATED"));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"BENCH_FAIL: {ex}");
            return 1;
        }
    }

    private static void PumpEvents(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private int CaptureAllScreenshots(string outDir)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            AppState.Instance.SetShowTechnicalDetails(false, persist: false);
            AppState.Instance.ExternalMonitor.Start();
            AppState.Instance.ExternalMonitor.StartLidMonitoring();
            AppState.Instance.Telemetry.Start();
            for (int i = 0; i < 25 && AppState.Instance.Telemetry.Latest is null; i++)
                PumpEvents(200);
            PumpEvents(2400);

            var win = new MainWindow
            {
                WindowState = WindowState.Normal,
                Width = 1320,
                Height = 820,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = 0,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            win.Show();
            PumpEvents(300);

            win.WindowState = WindowState.Normal;
            win.Width = 1320;
            win.Height = 820;
            win.UpdateLayout();

            string[] tabKeys = { "Home", "Performance", "ApuTuning", "Cooling", "Battery", "Games", "History", "DisplayInput", "Peripherals", "Processes", "Updates", "System" };

            foreach (var theme in new[] { "Dark", "Light" })
            {
                AppState.Instance.SetThemeMode(theme, persist: false);
                var bgColor = string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase)
                    ? System.Windows.Media.Color.FromRgb(243, 246, 250)
                    : System.Windows.Media.Color.FromRgb(13, 17, 23);
                var bgBrush = new SolidColorBrush(bgColor);

                foreach (var key in tabKeys)
                {
                    win.NavigateTo(key);
                    PumpEvents(key == "Updates" ? 2200 : 360);
                    win.WindowState = WindowState.Normal;
                    win.Width = 1320;
                    win.Height = 820;
                    win.UpdateLayout();
                    PumpEvents(120);

                    int w = Math.Max(1320, (int)Math.Ceiling(win.ActualWidth));
                    int h = Math.Max(820, (int)Math.Ceiling(win.ActualHeight));

                    var dv = new DrawingVisual();
                    using (var dc = dv.RenderOpen())
                    {
                        dc.DrawRectangle(bgBrush, null, new Rect(0, 0, w, h));
                        dc.DrawRectangle(new VisualBrush(win) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
                    }

                    var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(dv);

                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(rtb));
                    string filePath = Path.Combine(outDir, $"{key.ToLowerInvariant()}-{theme.ToLowerInvariant()}.png");
                    using (var fs = File.Create(filePath))
                        encoder.Save(fs);
                }
            }

            AppState.Instance.SetShowTechnicalDetails(AppState.Instance.Config.Current.ShowTechnicalDetails, persist: false);
            AppState.Instance.ApplyConfiguredTheme();
            win.ForceExit(shutdownApp: false);
            Console.WriteLine($"CAPTURE_SCREENSHOTS_OK -> {outDir}");
            Environment.Exit(0);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"CAPTURE_SCREENSHOTS_FAIL: {ex}");
            return 1;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _showWaitReg?.Unregister(null); } catch { }
        try { _exitWaitReg?.Unregister(null); } catch { }
        _showWaitReg = null;
        _exitWaitReg = null;
        _showEvent?.Dispose();
        _exitEvent?.Dispose();

        AppState.Instance.Dispose();

        if (_ownsMutex && _singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
