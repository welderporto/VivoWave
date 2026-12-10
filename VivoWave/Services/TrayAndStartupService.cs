using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32.TaskScheduler;
using WinForms = System.Windows.Forms;
using VivoWave.Models;
using VivoWave.Views;

namespace VivoWave.Services;

public sealed class TrayAndStartupService : IDisposable
{
    public const string ScheduledTaskName = "VivoWave_AutoStart";

    private readonly ConfigService _config;
    private readonly AtkAcpiService _acpi;
    private WinForms.NotifyIcon? _notifyIcon;
    private Icon? _baseLogoIcon;
    private Icon? _dynamicIcon;
    private string _lastRenderedIconKey = string.Empty;
    private Window? _hubWindow;
    private TrayHub? _hub;
    private TelemetrySnapshot? _latest;
    private bool _openingMainWindow;

    public event System.Action? ShowWindowRequested;
    public event System.Action<string>? NavigateRequested;
    public event System.Action? ExitRequested;
    public event Func<int, (bool Success, string Message)>? FanModeSelectedFromTray;
    public event Func<int, (bool Success, string Message)>? BatteryLimitSelectedFromTray;
    public event Func<(bool Success, string Message)>? PresentationModeToggleRequested;
    public event Func<(bool Success, string Message)>? OverlayToggleRequested;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out WindowRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    public TrayAndStartupService(ConfigService config, AtkAcpiService acpi)
    {
        _config = config;
        _acpi = acpi;
    }

    public void InitializeTray()
    {
        if (_notifyIcon is not null) return;

        _baseLogoIcon = LoadOrCreateTrayIcon();
        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _baseLogoIcon,
            Text = "VivoWave",
            Visible = true
        };
        RefreshTrayIcon();
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left && _openingMainWindow)
            {
                _openingMainWindow = false;
                return;
            }
            if (e.Button is WinForms.MouseButtons.Left or WinForms.MouseButtons.Right)
                RunOnUiThread(OpenHub);
        };
        _notifyIcon.MouseDoubleClick += (_, e) => RunOnUiThread(() =>
        {
            if (e.Button != WinForms.MouseButtons.Left) return;
            _openingMainWindow = true;
            CloseHub();
            ShowWindowRequested?.Invoke();
        });
        _notifyIcon.BalloonTipClicked += (_, _) => RunOnUiThread(() => NavigateRequested?.Invoke("Cooling"));
    }

    private void OpenHub()
    {
        if (_hubWindow is not null)
        {
            CloseHub();
            return;
        }

        var hub = new TrayHub(_config);
        hub.NavigateRequested += page => { CloseHub(); NavigateRequested?.Invoke(page); };
        hub.OpenRequested += () => { CloseHub(); ShowWindowRequested?.Invoke(); };
        hub.ExitRequested += () => { CloseHub(); ExitRequested?.Invoke(); };
        hub.CloseRequested += CloseHub;
        hub.FanRequested += mode => FanModeSelectedFromTray?.Invoke(mode) ?? (false, "Controle indisponível.");
        hub.BatteryRequested += limit => BatteryLimitSelectedFromTray?.Invoke(limit) ?? (false, "Controle indisponível.");
        hub.PresentationRequested += () => PresentationModeToggleRequested?.Invoke() ?? (false, "Controle indisponível.");
        hub.OverlayRequested += () => OverlayToggleRequested?.Invoke() ?? (false, "Controle indisponível.");
        hub.Refresh(_latest);

        var scroll = new System.Windows.Controls.ScrollViewer
        {
            Content = hub,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto
        };
        var window = new Window
        {
            Title = "Atalhos do VivoWave",
            Content = scroll,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true,
            SizeToContent = SizeToContent.WidthAndHeight,
            Opacity = 0
        };
        window.Closed += (_, _) => { _hubWindow = null; _hub = null; };
        _hubWindow = window;
        _hub = hub;

        var mouse = WinForms.Cursor.Position;
        var workArea = WinForms.Screen.FromPoint(mouse).WorkingArea;
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        const uint moveOnly = 0x0001 | 0x0004 | 0x0010; // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
        SetWindowPos(hwnd, IntPtr.Zero, workArea.Left, workArea.Top, 0, 0, moveOnly);
        window.MaxHeight = Math.Max(1, workArea.Height / System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleY - 8);
        window.Show();
        if (GetWindowRect(hwnd, out var rect))
        {
            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            int left = Math.Clamp(mouse.X - width, workArea.Left, Math.Max(workArea.Left, workArea.Right - width));
            int top = Math.Clamp(mouse.Y - height - 8, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - height));
            SetWindowPos(hwnd, IntPtr.Zero, left, top, 0, 0, moveOnly);
        }
        window.Opacity = 1;
        window.Deactivated += (_, _) => CloseHub();
        window.Activate();
        hub.FocusCloseButton();
    }

    private void CloseHub()
    {
        var window = _hubWindow;
        if (window is null) return;
        _hubWindow = null;
        window.Close();
    }

    public void UpdateSnapshot(TelemetrySnapshot snapshot)
    {
        RunOnUiThread(() =>
        {
            _latest = snapshot;
            if (_notifyIcon is not null)
            {
                string temp = snapshot.CpuTempC is double value ? $"{value:F1} °C" : "— °C";
                string rpm = snapshot.CpuFanRpm is int speed ? $"{speed} RPM" : "— RPM";
                _notifyIcon.Text = $"VivoWave · {temp} · {rpm}";
            }
            RefreshTrayIcon();
            _hub?.Refresh(snapshot);
        });
    }

    public void RefreshTrayIcon()
    {
        RunOnUiThread(() =>
        {
            if (_notifyIcon is null) return;
            string mode = _config.Current.TrayIconMode ?? "Logo";

            if (string.Equals(mode, "Temperature", StringComparison.OrdinalIgnoreCase))
            {
                int? tempVal = _latest?.CpuTempC is double t ? (int)Math.Round(t) : null;
                string label = tempVal is int tv ? $"{tv}°" : "--";
                Color accent = tempVal switch
                {
                    >= 85 => Color.FromArgb(239, 68, 68),
                    >= 65 => Color.FromArgb(245, 158, 11),
                    _ => Color.FromArgb(56, 189, 248)
                };
                string key = $"T:{label}:{accent.ToArgb()}";
                ApplyDynamicBadgeIcon(key, label, accent);
                return;
            }

            if (string.Equals(mode, "Battery", StringComparison.OrdinalIgnoreCase))
            {
                int? batVal = _latest?.BatteryPct;
                string label = batVal is int bv ? $"{bv}" : "--";
                Color accent = batVal switch
                {
                    < 20 => Color.FromArgb(239, 68, 68),
                    <= 40 => Color.FromArgb(245, 158, 11),
                    _ => Color.FromArgb(74, 222, 128)
                };
                string key = $"B:{label}:{accent.ToArgb()}";
                ApplyDynamicBadgeIcon(key, label, accent);
                return;
            }

            if (_lastRenderedIconKey != "Logo" && _baseLogoIcon is not null)
            {
                _lastRenderedIconKey = "Logo";
                _notifyIcon.Icon = _baseLogoIcon;
                _dynamicIcon?.Dispose();
                _dynamicIcon = null;
            }
        });
    }

    private void ApplyDynamicBadgeIcon(string cacheKey, string text, Color accent)
    {
        if (_notifyIcon is null || _lastRenderedIconKey == cacheKey)
            return;

        Icon? nextIcon = CreateBadgeIcon(text, accent);
        if (nextIcon is null) return;

        var old = _dynamicIcon;
        _dynamicIcon = nextIcon;
        _lastRenderedIconKey = cacheKey;
        _notifyIcon.Icon = nextIcon;
        old?.Dispose();
    }

    private static Icon? CreateBadgeIcon(string text, Color accent)
    {
        try
        {
            using var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                using var bgBrush = new SolidBrush(Color.FromArgb(240, 15, 23, 42));
                using var borderPen = new Pen(accent, 2.2f);
                g.FillEllipse(bgBrush, 1, 1, 29, 29);
                g.DrawEllipse(borderPen, 1.5f, 1.5f, 28, 28);

                float fontSize = text.Length >= 3 ? 11.5f : 13.5f;
                using var font = new Font("Segoe UI", fontSize, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                using var textBrush = new SolidBrush(accent);
                using var fmt = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center
                };
                g.DrawString(text, font, textBrush, new RectangleF(0, 1, 32, 31), fmt);
            }

            IntPtr hIcon = bmp.GetHicon();
            try
            {
                using var temp = Icon.FromHandle(hIcon);
                return (Icon)temp.Clone();
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    public void ShowBalloon(string title, string text, WinForms.ToolTipIcon icon = WinForms.ToolTipIcon.Warning)
    {
        if (_notifyIcon is null) return;
        RunOnUiThread(() => _notifyIcon?.ShowBalloonTip(4000, title, text, icon));
    }

    private static void RunOnUiThread(System.Action action)
    {
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null || disp.HasShutdownStarted || disp.HasShutdownFinished)
            return;
        if (disp.CheckAccess())
            action();
        else
            disp.BeginInvoke(action);
    }

    public bool IsAutoStartTaskRegistered()
    {
        try
        {
            using var ts = new TaskService();
            return ts.GetTask(ScheduledTaskName) is not null;
        }
        catch
        {
            return false;
        }
    }

    public (bool Success, string Message) SetAutoStartTask(bool enable)
    {
        if (!AsusServicesManager.IsAdministrator())
            return (false, "É necessário abrir como Administrador para alterar a inicialização automática.");

        try
        {
            using var ts = new TaskService();
            if (!enable)
            {
                ts.RootFolder.DeleteTask(ScheduledTaskName, exceptionOnNotExists: false);
                return (true, "Inicialização automática com o Windows desativada.");
            }

            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
                return (false, "Não foi possível localizar o executável do aplicativo.");

            var td = ts.NewTask();
            td.RegistrationInfo.Description = "Inicia o VivoWave na bandeja do sistema ao entrar no Windows.";
            td.Principal.RunLevel = TaskRunLevel.Highest;
            td.Triggers.Add(new LogonTrigger());
            td.Actions.Add(new ExecAction(exe, "--minimized"));
            td.Settings.DisallowStartIfOnBatteries = false;
            td.Settings.StopIfGoingOnBatteries = false;
            td.Settings.ExecutionTimeLimit = TimeSpan.Zero;
            td.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;

            ts.RootFolder.RegisterTaskDefinition(ScheduledTaskName, td);
            return (true, AppState.Instance.ShowTechnicalDetails
                ? "Tarefa Agendada elevada criada com sucesso (VivoWave_AutoStart)."
                : "Inicialização automática com o Windows ativada.");
        }
        catch (Exception ex)
        {
            return (false, $"Não foi possível configurar a inicialização automática ({ex.Message}).");
        }
    }

    public void MaybeReapplyBatteryOnStartup()
    {
        var cfg = _config.Current;
        if (!cfg.ExclusiveModeEnabled || !cfg.StartupReapplyBatteryLimit)
            return;

        int target = cfg.BatteryLimitPct;
        if (cfg.OneTimeFullChargeUntilUtc is DateTime until && DateTime.UtcNow < until)
            target = 100;

        _acpi.SetBatteryLimit(target, cfg.Custom60Validated, AsusServicesManager.IsAdministrator());
    }

    private static Icon LoadOrCreateTrayIcon()
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/vivowave.ico"));
            if (res?.Stream is not null)
            {
                using (res.Stream)
                {
                    return new Icon(res.Stream, new System.Drawing.Size(32, 32));
                }
            }
        }
        catch { }

        // Fallback seguro liberando o HICON temporário para evitar leak GDI
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(0, 120, 212));
            using var pen = new Pen(Color.White, 2);
            g.DrawRectangle(pen, 1, 1, 29, 29);
            using var font = new Font("Segoe UI", 11, System.Drawing.FontStyle.Bold);
            g.DrawString("VC", font, Brushes.White, new PointF(3, 6));
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        CloseHub();
        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }
        _dynamicIcon?.Dispose();
        _dynamicIcon = null;
        _baseLogoIcon?.Dispose();
        _baseLogoIcon = null;
    }
}
