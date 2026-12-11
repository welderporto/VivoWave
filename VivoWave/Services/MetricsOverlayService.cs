using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using VivoWave.Views;
using WinForms = System.Windows.Forms;

namespace VivoWave.Services;

/// <summary>
/// Coordena o Overlay de Métricas (OSD) em segundo plano, atalho global Ctrl+Shift+Alt+O,
/// modo arrastar destravável na interface ou por tecla modificadora, encaixe nos cantos e loop ETW FPS.
/// </summary>
public sealed class MetricsOverlayService : IDisposable
{
    private const int HOTKEY_ID = 0x5657;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_O = 0x4F;
    private const int WM_HOTKEY = 0x0312;

    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private readonly ConfigService _config;
    private readonly TelemetryService _telemetry;
    private readonly GpuTelemetryService _gpuTelemetry;
    private readonly GameWatcherService _gameWatcher;

    private HotkeyWindow? _hotkeyWindow;
    private MetricsOverlayWindow? _window;
    private EtwFpsMonitor? _fpsMonitor;
    private DispatcherTimer? _updateTimer;
    private DispatcherTimer? _dragKeyTimer;
    private DispatcherTimer? _watchTimer;
    private int _tickCount;
    private int _nonGameTicks;
    private int? _lastPid;
    private bool _lastFgDesktop;
    private bool _lastFgHas3D;
    private readonly char[] _procNameScratch = new char[520];
    private readonly object _fpsLock = new();

    private static readonly string[] OverlayGraphicsModules =
    {
        "d3d12.dll", "d3d11.dll", "d3d10.dll", "d3d9.dll", "dxgi.dll",
        "vulkan-1.dll", "opengl32.dll", "UnityPlayer.dll"
    };

    public bool IsEnabled => _config.Current.OverlayEnabled;
    public bool IsDragUnlocked { get; private set; }
    public bool IsWindowVisible => _window is not null;

    public string FpsBackendStatus
    {
        get
        {
            if (_fpsMonitor?.IsAvailable == true)
                return "Medição de FPS ETW DxgKrnl ativa";
            if (!string.IsNullOrWhiteSpace(_fpsMonitor?.StatusReason))
                return _fpsMonitor!.StatusReason;
            if (!AsusServicesManager.IsAdministrator())
                return "Disponível como Administrador";
            return _config.Current.OverlayEnabled && _config.Current.OverlayGameOnly
                ? "Em espera para economizar memória (ETW sob demanda em jogos)"
                : "Pronto (ETW sob demanda)";
        }
    }

    public event Action<bool>? OverlayStateChanged;
    public event Action<string>? OverlayModeChanged;
    public event Action<int>? OverlayScaleChanged;
    public event Action<bool>? DragUnlockedChanged;

    private static readonly string[] ModesOrder = { "Light", "Default", "Full", "Complete", "Custom" };

    private static readonly HashSet<string> DesktopProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "ApplicationFrameHost",
        "Taskmgr", "SystemSettings", "chrome", "msedge", "firefox", "opera", "brave", "Code", "devenv",
        "WindowsTerminal", "powershell", "cmd", "discord", "Spotify", "notepad", "notepad++", "VivoWave"
    };

    public MetricsOverlayService(
        ConfigService config,
        TelemetryService telemetry,
        GpuTelemetryService gpuTelemetry,
        GameWatcherService gameWatcher)
    {
        _config = config;
        _telemetry = telemetry;
        _gpuTelemetry = gpuTelemetry;
        _gameWatcher = gameWatcher;
    }

    public void Start()
    {
        RunOnUiThread(() =>
        {
            if (_hotkeyWindow is null)
                _hotkeyWindow = new HotkeyWindow(ToggleOverlay);

            ApplyOverlayLifecycle();
        });
    }

    public (bool Success, string Message) SetEnabled(bool enabled)
    {
        _config.Update(c => c.OverlayEnabled = enabled);
        if (!enabled && IsDragUnlocked)
        {
            IsDragUnlocked = false;
            DragUnlockedChanged?.Invoke(false);
        }

        RunOnUiThread(ApplyOverlayLifecycle);
        OverlayStateChanged?.Invoke(enabled);
        return (true, enabled
            ? "Overlay de Métricas ativado (use Ctrl+Shift+Alt+O para ligar/desligar nos jogos)."
            : "Overlay de Métricas desativado.");
    }

    public void RefreshLifecycle() => RunOnUiThread(ApplyOverlayLifecycle);

    private void ApplyOverlayLifecycle()
    {
        if (!_config.Current.OverlayEnabled)
        {
            HideOverlayInternal(keepStandbyWatch: false);
            return;
        }

        if (!_config.Current.OverlayGameOnly || IsDragUnlocked)
        {
            _watchTimer?.Stop();
            ShowOverlayInternal();
            return;
        }

        if (_window is not null)
        {
            RefreshOnce();
            return;
        }

        StartStandbyWatch();
    }

    private void StartStandbyWatch()
    {
        if (_watchTimer is null)
        {
            _watchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _watchTimer.Tick += (_, _) => EvaluateStandbyWatch();
        }
        _watchTimer.Start();
        EvaluateStandbyWatch();
    }

    private void EvaluateStandbyWatch()
    {
        var cfg = _config.Current;
        if (!cfg.OverlayEnabled)
        {
            _watchTimer?.Stop();
            return;
        }

        if (!cfg.OverlayGameOnly || IsDragUnlocked || _gameWatcher.ActiveRule is not null)
        {
            _watchTimer?.Stop();
            _nonGameTicks = 0;
            ShowOverlayInternal();
            return;
        }

        int fgPid = EtwFpsMonitor.GetForegroundPid();
        if (fgPid != _lastPid)
        {
            _lastPid = fgPid;
            _lastFgDesktop = IsDesktopAppPid(fgPid);
            _lastFgHas3D = !_lastFgDesktop && NativeProcessHelper.HasAnyModule(fgPid, OverlayGraphicsModules);
        }

        if (!_lastFgDesktop && _lastFgHas3D)
        {
            _watchTimer?.Stop();
            _nonGameTicks = 0;
            ShowOverlayInternal();
        }
    }

    public void ToggleOverlay() => SetEnabled(!IsEnabled);

    public void SetMode(string mode)
    {
        string norm = ModesOrder.Contains(mode, StringComparer.OrdinalIgnoreCase)
            ? ModesOrder.First(m => m.Equals(mode, StringComparison.OrdinalIgnoreCase))
            : "Default";
        _config.Update(c => c.OverlayMode = norm);
        OverlayModeChanged?.Invoke(norm);
        RunOnUiThread(RefreshOnce);
    }

    public void CycleMode()
    {
        string current = _config.Current.OverlayMode ?? "Default";
        int idx = Array.FindIndex(ModesOrder, m => m.Equals(current, StringComparison.OrdinalIgnoreCase));
        string next = ModesOrder[(idx + 1) % ModesOrder.Length];
        SetMode(next);
    }

    public void RefreshNow() => RunOnUiThread(RefreshOnce);

    public void SetScale(int percent)
    {
        int clamped = Math.Clamp(percent, 50, 200);
        _config.Update(c => c.OverlayScalePercent = clamped);
        OverlayScaleChanged?.Invoke(clamped);
        RunOnUiThread(() => _window?.ApplyAppearance(clamped, _config.Current.OverlayOpacityPercent));
    }

    public void SetOpacity(int percent)
    {
        int clamped = Math.Clamp(percent, 35, 100);
        _config.Update(c => c.OverlayOpacityPercent = clamped);
        RunOnUiThread(() => _window?.ApplyAppearance(_config.Current.OverlayScalePercent, clamped));
    }

    public void SetDragUnlocked(bool unlocked)
    {
        IsDragUnlocked = unlocked;
        if (unlocked && !_config.Current.OverlayEnabled)
            SetEnabled(true);

        RunOnUiThread(() =>
        {
            if (_window is null && unlocked)
                ShowOverlayInternal();
            if (_window is not null)
            {
                if (unlocked && !_window.IsVisible)
                    _window.Show();
                _window.SetInteractive(unlocked, dragBanner: unlocked);
                _window.EnsureTopmost();
            }
        });
        DragUnlockedChanged?.Invoke(unlocked);
    }

    public void SnapToCorner(string corner)
    {
        if (!_config.Current.OverlayEnabled)
            SetEnabled(true);

        RunOnUiThread(() =>
        {
            if (_window is null) ShowOverlayInternal();
            if (_window is null) return;

            _window.UpdateLayout();
            var wa = SystemParameters.WorkArea;
            double w = _window.ActualWidth > 20 ? _window.ActualWidth : 440;
            double h = _window.ActualHeight > 16 ? _window.ActualHeight : 56;
            const double pad = 18;

            var (left, top) = corner switch
            {
                "TopRight" => (wa.Right - w - pad, wa.Top + pad),
                "BottomLeft" => (wa.Left + pad, wa.Bottom - h - pad),
                "BottomRight" => (wa.Right - w - pad, wa.Bottom - h - pad),
                _ => (wa.Left + pad, wa.Top + pad)
            };

            left = Math.Clamp(left, wa.Left, Math.Max(wa.Left, wa.Right - w));
            top = Math.Clamp(top, wa.Top, Math.Max(wa.Top, wa.Bottom - h));

            _window.Left = left;
            _window.Top = top;
            _config.Update(c =>
            {
                c.OverlayLeft = Math.Round(left);
                c.OverlayTop = Math.Round(top);
            });
            _window.EnsureTopmost();
        });
    }

    public void ResetPosition()
    {
        _config.Update(c =>
        {
            c.OverlayLeft = 18;
            c.OverlayTop = 18;
            c.OverlayScalePercent = 100;
        });
        OverlayScaleChanged?.Invoke(100);
        RunOnUiThread(() =>
        {
            if (_window is not null)
            {
                _window.Left = 18;
                _window.Top = 18;
                _window.ApplyAppearance(100, _config.Current.OverlayOpacityPercent);
            }
        });
    }

    private void ShowOverlayInternal()
    {
        _watchTimer?.Stop();
        _nonGameTicks = 0;

        lock (_fpsLock)
        {
            if (_fpsMonitor is null)
            {
                _fpsMonitor = new EtwFpsMonitor();
                _fpsMonitor.TryStart();
            }
        }

        if (_window is null)
        {
            var w = new MetricsOverlayWindow();
            var cfg = _config.Current;
            w.Left = Math.Max(0, cfg.OverlayLeft);
            w.Top = Math.Max(0, cfg.OverlayTop);
            w.ApplyAppearance(cfg.OverlayScalePercent, cfg.OverlayOpacityPercent);
            w.PositionChanged += (left, top) => _config.Update(c =>
            {
                c.OverlayLeft = Math.Round(left);
                c.OverlayTop = Math.Round(top);
            });
            w.ModeCycleRequested += CycleMode;
            w.ScaleDeltaRequested += delta => SetScale(_config.Current.OverlayScalePercent + delta);
            w.ScaleResetRequested += () => SetScale(100);
            _window = w;
        }

        _window.ApplyAppearance(_config.Current.OverlayScalePercent, _config.Current.OverlayOpacityPercent);
        RefreshOnce();
        if (!_window.IsVisible)
            _window.Show();
        _window.SetInteractive(IsDragUnlocked, dragBanner: IsDragUnlocked);
        _window.EnsureTopmost();

        if (_updateTimer is null)
        {
            _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
            _updateTimer.Tick += (_, _) => RefreshOnce();
        }
        _updateTimer.Start();

        if (_dragKeyTimer is null)
        {
            _dragKeyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _dragKeyTimer.Tick += (_, _) => CheckModifierDragMode();
        }
        _dragKeyTimer.Start();
    }

    private void HideOverlayInternal() => HideOverlayInternal(keepStandbyWatch: false);

    private void HideOverlayInternal(bool keepStandbyWatch)
    {
        _dragKeyTimer?.Stop();
        _updateTimer?.Stop();
        if (!keepStandbyWatch)
            _watchTimer?.Stop();

        if (_window is not null)
        {
            try
            {
                _window.SetInteractive(false, dragBanner: false);
                _window.Close();
            }
            catch { }
            _window = null;
        }
        lock (_fpsLock)
        {
            _fpsMonitor?.Dispose();
            _fpsMonitor = null;
        }
        _gpuTelemetry.ReleaseTransientResources();

        if (keepStandbyWatch && _config.Current.OverlayEnabled && _config.Current.OverlayGameOnly && !IsDragUnlocked)
            StartStandbyWatch();

        MemoryHelper.TrimWorkingSet();
    }

    private void CheckModifierDragMode()
    {
        if (_window is null || !_window.IsVisible) return;
        bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
        bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
        bool alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        bool combo = ctrl && shift && alt;
        _window.SetInteractive(IsDragUnlocked || combo, dragBanner: IsDragUnlocked);
    }

    private void RefreshOnce()
    {
        if (_window is null || !_config.Current.OverlayEnabled) return;

        var cfg = _config.Current;
        string mode = cfg.OverlayMode ?? "Default";
        bool isLight = string.Equals(mode, "Light", StringComparison.OrdinalIgnoreCase);
        bool isDefault = string.Equals(mode, "Default", StringComparison.OrdinalIgnoreCase);
        bool isFull = string.Equals(mode, "Full", StringComparison.OrdinalIgnoreCase);
        bool isComplete = string.Equals(mode, "Complete", StringComparison.OrdinalIgnoreCase);
        bool isCustom = string.Equals(mode, "Custom", StringComparison.OrdinalIgnoreCase);

        bool showFps = !isCustom || cfg.OverlayShowFps;
        bool show1Low = isComplete || (isCustom && cfg.OverlayShowOnePercentLow);
        bool showCpu = !isCustom || cfg.OverlayShowCpu;
        bool showGpu = !isCustom || cfg.OverlayShowGpu;
        bool showFans = isCustom ? cfg.OverlayShowFans : !isLight;
        bool showChart = isCustom ? cfg.OverlayShowChart : !isLight;
        bool showPower = isCustom ? cfg.OverlayShowPower : !isLight;
        bool showUsage = isCustom ? cfg.OverlayShowUsage : (isFull || isComplete);
        bool showClocks = isCustom ? cfg.OverlayShowClocks : isComplete;
        bool showRam = isCustom ? cfg.OverlayShowRam : (isFull || isComplete);
        bool showVram = isCustom ? cfg.OverlayShowVram : (isFull || isComplete);
        bool showDisk = isCustom ? cfg.OverlayShowDisk : isComplete;
        bool showNetwork = isCustom ? cfg.OverlayShowNetwork : isComplete;
        bool showBattery = isCustom ? cfg.OverlayShowBattery : (cfg.OverlayShowBattery && !isLight);

        if (!isLight && !isDefault && !isFull && !isComplete && !isCustom)
            showFans = showChart = showPower = true;

        int? fps = null, oneLowFps = null;
        double? ft = null;
        int fgPid = EtwFpsMonitor.GetForegroundPid();
        lock (_fpsLock)
        {
            if (_fpsMonitor is not null)
                (fps, oneLowFps, ft, fgPid) = _fpsMonitor.SampleForegroundFps();
        }

        if (fgPid != _lastPid)
        {
            _lastPid = fgPid;
            _lastFgDesktop = IsDesktopAppPid(fgPid);
            _lastFgHas3D = !_lastFgDesktop && NativeProcessHelper.HasAnyModule(fgPid, OverlayGraphicsModules);
        }

        if (cfg.OverlayGameOnly && !IsDragUnlocked)
        {
            bool looksLikeGame = _gameWatcher.ActiveRule is not null || (!_lastFgDesktop && ((fps ?? 0) >= 6 || _lastFgHas3D));
            if (!looksLikeGame)
            {
                _nonGameTicks++;
                if (_window.IsVisible) _window.Hide();
                if (_nonGameTicks >= 3)
                {
                    _nonGameTicks = 0;
                    HideOverlayInternal(keepStandbyWatch: true);
                }
                return;
            }
            _nonGameTicks = 0;
            if (!_window.IsVisible)
            {
                _window.Show();
                _window.EnsureTopmost();
            }
        }
        else if (!_window.IsVisible)
        {
            _window.Show();
            _window.EnsureTopmost();
        }

        _tickCount++;
        if (_tickCount % 5 == 0)
            _window.EnsureTopmost();

        var snap = _telemetry.Latest;
        var extra = _gpuTelemetry.Collect(
            needPower: showPower,
            needUsage: showUsage || showChart,
            needClocks: showClocks,
            needRam: showRam,
            needVram: showVram,
            needDisk: showDisk,
            needNet: showNetwork);

        int? fallbackFreq = snap?.CpuFreqMhz is double f ? (int)Math.Round(f) : null;
        int? cpuFreq = extra.RealCpuClockMhz ?? fallbackFreq;
        int? cpuUsage = snap?.CpuUsagePct is double u ? (int)Math.Round(u) : null;

        var frame = new MetricsOverlayFrameData(
            Mode: mode,
            Fps: fps,
            OnePercentLowFps: oneLowFps,
            FrametimeMs: ft,
            HasDedicatedGpu: extra.HasDedicatedGpu,
            CpuTempC: snap?.CpuTempC,
            GpuTempC: extra.GpuTempC,
            CpuFanRpm: snap?.CpuFanRpm,
            GpuFanRpm: snap?.GpuFanRpm,
            CpuPowerW: extra.CpuPowerW,
            GpuPowerW: extra.GpuPowerW,
            CpuUsagePct: cpuUsage,
            GpuUsagePct: extra.GpuUsagePct,
            CpuClockMhz: cpuFreq,
            GpuClockMhz: extra.GpuClockMhz,
            RamUsedGb: extra.RamUsedGb,
            RamTotalGb: extra.RamTotalGb,
            RamUsagePct: extra.RamUsagePct,
            VramUsedGb: extra.VramUsedGb,
            DiskUsagePct: extra.DiskUsagePct,
            DiskThroughputMbS: extra.DiskThroughputMbS,
            NetDownKbS: extra.NetDownKbS,
            NetUpKbS: extra.NetUpKbS,
            BatteryPct: snap?.BatteryPct,
            BatteryRateW: snap?.BatteryRateW ?? 0,
            BatteryOnline: snap?.BatteryPowerOnline ?? true,
            ShowFps: showFps,
            ShowOnePercentLow: show1Low,
            ShowCpu: showCpu,
            ShowGpu: showGpu,
            ShowFans: showFans,
            ShowChart: showChart,
            ShowPower: showPower,
            ShowUsage: showUsage,
            ShowClocks: showClocks,
            ShowRam: showRam,
            ShowVram: showVram,
            ShowDisk: showDisk,
            ShowNetwork: showNetwork,
            ShowBattery: showBattery);

        _window.UpdateMetrics(frame);
    }

    private bool IsDesktopAppPid(int pid)
    {
        if (pid <= 4) return true;
        string? name = NativeProcessHelper.GetProcessNameByPid(pid, _procNameScratch);
        return string.IsNullOrWhiteSpace(name) || DesktopProcessNames.Contains(name);
    }

    private static void RunOnUiThread(Action action)
    {
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null || disp.HasShutdownStarted || disp.HasShutdownFinished) return;
        if (disp.CheckAccess()) action();
        else disp.BeginInvoke(action);
    }

    public void Dispose()
    {
        RunOnUiThread(() =>
        {
            HideOverlayInternal();
            _window?.Close();
            _window = null;
            _hotkeyWindow?.Dispose();
            _hotkeyWindow = null;
        });
        _fpsMonitor?.Dispose();
    }

    private sealed class HotkeyWindow : WinForms.NativeWindow, IDisposable
    {
        private readonly Action _onHotkey;

        public HotkeyWindow(Action onHotkey)
        {
            _onHotkey = onHotkey;
            CreateHandle(new WinForms.CreateParams
            {
                Caption = "VivoWaveHotkeySink",
                Style = 0
            });
            RegisterHotKey(Handle, HOTKEY_ID, MOD_CONTROL | MOD_SHIFT | MOD_ALT | MOD_NOREPEAT, VK_O);
        }

        protected override void WndProc(ref WinForms.Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
                _onHotkey();
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                try { UnregisterHotKey(Handle, HOTKEY_ID); } catch { }
                try { DestroyHandle(); } catch { }
            }
        }
    }
}
