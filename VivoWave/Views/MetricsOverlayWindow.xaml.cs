using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace VivoWave.Views;

public sealed record MetricsOverlayFrameData(
    string Mode,
    int? Fps,
    int? OnePercentLowFps,
    double? FrametimeMs,
    bool HasDedicatedGpu,
    double? CpuTempC,
    double? GpuTempC,
    int? CpuFanRpm,
    int? GpuFanRpm,
    double? CpuPowerW,
    double? GpuPowerW,
    int? CpuUsagePct,
    int? GpuUsagePct,
    int? CpuClockMhz,
    int? GpuClockMhz,
    double RamUsedGb,
    double RamTotalGb,
    int RamUsagePct,
    double? VramUsedGb,
    int? DiskUsagePct,
    double? DiskThroughputMbS,
    double? NetDownKbS,
    double? NetUpKbS,
    int? BatteryPct,
    double BatteryRateW,
    bool BatteryOnline,
    bool ShowFps,
    bool ShowOnePercentLow,
    bool ShowCpu,
    bool ShowGpu,
    bool ShowFans,
    bool ShowChart,
    bool ShowPower,
    bool ShowUsage,
    bool ShowClocks,
    bool ShowRam,
    bool ShowVram,
    bool ShowDisk,
    bool ShowNetwork,
    bool ShowBattery);

public partial class MetricsOverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const int HistoryLength = 45;
    private readonly double[] _cpuHist = new double[HistoryLength];
    private readonly double[] _gpuHist = new double[HistoryLength];
    private int _histHead;

    private bool _interactive;
    private bool _manualDragBanner;
    private bool _dragging;
    private bool _dragMoved;
    private System.Windows.Point _dragStartScreen;
    private double _dragStartLeft;
    private double _dragStartTop;

    public event Action<double, double>? PositionChanged;
    public event Action? ModeCycleRequested;
    public event Action<int>? ScaleDeltaRequested;
    public event Action? ScaleResetRequested;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;

    public MetricsOverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyWindowStyles(clickThrough: true);
    }

    public void EnsureTopmost()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public void SetInteractive(bool interactive, bool dragBanner = false)
    {
        if (_interactive == interactive && _manualDragBanner == dragBanner) return;
        _interactive = interactive;
        _manualDragBanner = dragBanner;
        ApplyWindowStyles(clickThrough: !interactive);
        DragHintBar.Visibility = dragBanner ? Visibility.Visible : Visibility.Collapsed;
        OverlayRoot.BorderBrush = interactive
            ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(245, 56, 189, 248))
            : new SolidColorBrush(System.Windows.Media.Color.FromArgb(95, 56, 189, 248));
        Cursor = interactive ? System.Windows.Input.Cursors.SizeAll : System.Windows.Input.Cursors.Arrow;
    }

    private void ApplyWindowStyles(bool clickThrough)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int style = GetWindowLong(hwnd, GWL_EXSTYLE);
        style |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        if (clickThrough)
            style |= WS_EX_TRANSPARENT;
        else
            style &= ~WS_EX_TRANSPARENT;
        SetWindowLong(hwnd, GWL_EXSTYLE, style);
    }

    public void ApplyAppearance(int scalePercent, int opacityPercent)
    {
        double scale = Math.Clamp(scalePercent, 50, 200) / 100.0;
        OverlayScaleTransform.ScaleX = scale;
        OverlayScaleTransform.ScaleY = scale;

        byte alpha = (byte)Math.Round(Math.Clamp(opacityPercent, 35, 100) * 2.55);
        OverlayRoot.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, 11, 15, 23));
    }

    public void UpdateMetrics(MetricsOverlayFrameData d)
    {
        // FPS + Frametime + 1% Low
        FpsColumn.Visibility = d.ShowFps ? Visibility.Visible : Visibility.Collapsed;
        if (d.ShowFps)
        {
            if (d.Fps is int fps)
            {
                FpsValueText.Text = fps.ToString();
                FpsValueText.Foreground = new SolidColorBrush(fps >= 60
                    ? System.Windows.Media.Color.FromRgb(74, 222, 128)
                    : fps >= 30
                        ? System.Windows.Media.Color.FromRgb(250, 204, 21)
                        : System.Windows.Media.Color.FromRgb(248, 113, 113));
                FpsSubText.Text = d.FrametimeMs is double ft ? $"{ft:F1} ms" : "FPS";
            }
            else
            {
                FpsValueText.Text = "--";
                FpsValueText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
                FpsSubText.Text = "FPS";
            }

            if (d.ShowOnePercentLow && d.OnePercentLowFps is int low)
            {
                FpsLowText.Text = $"1% {low}";
                FpsLowText.Visibility = Visibility.Visible;
            }
            else
            {
                FpsLowText.Visibility = Visibility.Collapsed;
            }
        }

        // GPU / iGPU + CPU Temperaturas e RPM
        TempColumn.Visibility = (d.ShowGpu || d.ShowCpu) ? Visibility.Visible : Visibility.Collapsed;
        GpuTempRow.Visibility = d.ShowGpu ? Visibility.Visible : Visibility.Collapsed;
        CpuTempRow.Visibility = d.ShowCpu ? Visibility.Visible : Visibility.Collapsed;

        double? effectiveGpuTemp = d.HasDedicatedGpu ? d.GpuTempC : (d.GpuTempC ?? d.CpuTempC);
        GpuTempLabel.Text = d.HasDedicatedGpu ? "GPU:" : "iGPU:";
        GpuTempText.Text = effectiveGpuTemp is double gt ? $"{gt:F0}°" : "--°";
        CpuTempText.Text = d.CpuTempC is double ct ? $"{ct:F0}°" : "--°";
        CpuTempText.Foreground = new SolidColorBrush(d.CpuTempC >= 88
            ? System.Windows.Media.Color.FromRgb(248, 113, 113)
            : d.CpuTempC >= 76
                ? System.Windows.Media.Color.FromRgb(251, 191, 36)
                : System.Windows.Media.Color.FromRgb(56, 189, 248));

        GpuFanText.Visibility = d.ShowFans ? Visibility.Visible : Visibility.Collapsed;
        CpuFanText.Visibility = d.ShowFans ? Visibility.Visible : Visibility.Collapsed;
        GpuFanText.Text = d.GpuFanRpm is int gr ? $"{gr} RPM" : string.Empty;
        CpuFanText.Text = d.CpuFanRpm is int cr ? $"{cr} RPM" : string.Empty;

        // Mini grafico
        ChartColumn.Visibility = d.ShowChart ? Visibility.Visible : Visibility.Collapsed;

        // Potencia (W) — nunca exibe placeholder "-- W" morto para iGPU sem sensor dedicado
        PowerColumn.Visibility = d.ShowPower ? Visibility.Visible : Visibility.Collapsed;
        double? fallbackDraw = !d.BatteryOnline && Math.Abs(d.BatteryRateW) > 0.2 ? Math.Abs(d.BatteryRateW) : null;
        double? cpuP = d.CpuPowerW ?? fallbackDraw;
        if (d.ShowGpu && d.HasDedicatedGpu && d.GpuPowerW is double gp)
        {
            GpuPowerText.Text = $"{gp:F1}W";
            GpuPowerText.Visibility = Visibility.Visible;
        }
        else
        {
            GpuPowerText.Visibility = Visibility.Collapsed;
        }

        if (d.ShowCpu && cpuP is double cp)
        {
            CpuPowerText.Text = d.HasDedicatedGpu ? $"{cp:F1}W" : $"APU {cp:F1}W";
            CpuPowerText.Visibility = Visibility.Visible;
        }
        else
        {
            CpuPowerText.Text = d.ShowPower ? "-- W" : string.Empty;
            CpuPowerText.Visibility = d.ShowCpu ? Visibility.Visible : Visibility.Collapsed;
        }

        // Uso (%)
        int cpuPct = Math.Clamp(d.CpuUsagePct ?? 0, 0, 100);
        int gpuPct = Math.Clamp(d.GpuUsagePct ?? 0, 0, 100);
        UsageColumn.Visibility = (d.ShowUsage && (d.ShowGpu || d.ShowCpu)) ? Visibility.Visible : Visibility.Collapsed;
        GpuUsageRow.Visibility = d.ShowGpu ? Visibility.Visible : Visibility.Collapsed;
        CpuUsageRow.Visibility = d.ShowCpu ? Visibility.Visible : Visibility.Collapsed;
        GpuUsageText.Text = d.GpuUsagePct is int gu ? $"{gu,3}%" : " --%";
        CpuUsageText.Text = d.CpuUsagePct is int cu ? $"{cu,3}%" : " --%";
        GpuUsageBar.Width = Math.Round(40.0 * gpuPct / 100.0);
        CpuUsageBar.Width = Math.Round(40.0 * cpuPct / 100.0);

        // Clocks (MHz)
        ClocksColumn.Visibility = d.ShowClocks ? Visibility.Visible : Visibility.Collapsed;
        if (d.ShowClocks)
        {
            CpuClockText.Text = d.CpuClockMhz is int cc ? $"{cc} MHz" : "-- MHz";
            if (d.ShowGpu && d.GpuClockMhz is int gc)
            {
                GpuClockText.Text = $"GPU {gc} MHz";
                GpuClockText.Visibility = Visibility.Visible;
            }
            else
            {
                GpuClockText.Visibility = Visibility.Collapsed;
            }
        }

        // Linha 2: RAM, VRAM, SSD, Rede, Bateria
        bool anyStripItem = false;

        if (d.ShowRam && d.RamTotalGb > 0)
        {
            RamChipText.Text = $"RAM {d.RamUsedGb:F1}/{d.RamTotalGb:F0} GB ({d.RamUsagePct}%)";
            RamChipText.Visibility = Visibility.Visible;
            anyStripItem = true;
        }
        else
        {
            RamChipText.Visibility = Visibility.Collapsed;
        }

        if (d.ShowVram && d.VramUsedGb is double vramGb)
        {
            VramChipText.Text = vramGb < 1.0
                ? $"VRAM {Math.Round(vramGb * 1024):F0} MB"
                : $"VRAM {vramGb:F1} GB";
            VramChipText.Visibility = Visibility.Visible;
            anyStripItem = true;
        }
        else
        {
            VramChipText.Visibility = Visibility.Collapsed;
        }

        if (d.ShowDisk && d.DiskUsagePct is int dPct)
        {
            string tp = d.DiskThroughputMbS is double dMb && dMb >= 0.1 ? $" · {dMb:F1} MB/s" : "";
            DiskChipText.Text = $"SSD {dPct}%{tp}";
            DiskChipText.Visibility = Visibility.Visible;
            anyStripItem = true;
        }
        else
        {
            DiskChipText.Visibility = Visibility.Collapsed;
        }

        if (d.ShowNetwork && (d.NetDownKbS is not null || d.NetUpKbS is not null))
        {
            double down = d.NetDownKbS ?? 0;
            double up = d.NetUpKbS ?? 0;
            NetChipText.Text = $"REDE ↓{FormatRate(down)} ↑{FormatRate(up)}";
            NetChipText.Visibility = Visibility.Visible;
            anyStripItem = true;
        }
        else
        {
            NetChipText.Visibility = Visibility.Collapsed;
        }

        if (d.ShowBattery && d.BatteryPct is not null)
        {
            string batState = d.BatteryOnline
                ? (d.BatteryRateW > 0.2 ? $"+{d.BatteryRateW:F1}W" : "AC")
                : $"-{Math.Abs(d.BatteryRateW):F1}W";
            BatChipText.Text = $"BAT {d.BatteryPct}% {batState}";
            BatChipText.Visibility = Visibility.Visible;
            anyStripItem = true;
        }
        else
        {
            BatChipText.Visibility = Visibility.Collapsed;
        }

        SystemStripRow.Visibility = anyStripItem ? Visibility.Visible : Visibility.Collapsed;

        // Oculta a linha principal caso o usuário deixe apenas itens da barra inferior no modo Personalizado
        bool anyMainItem = d.ShowFps || d.ShowGpu || d.ShowCpu || d.ShowChart || d.ShowPower || d.ShowUsage || d.ShowClocks;
        MainMetricsRow.Visibility = anyMainItem ? Visibility.Visible : Visibility.Collapsed;
        SystemStripRow.BorderThickness = anyMainItem ? new Thickness(0, 1, 0, 0) : new Thickness(0);
        SystemStripRow.Margin = anyMainItem ? new Thickness(0, 5, 0, 0) : new Thickness(0);
        SystemStripRow.Padding = anyMainItem ? new Thickness(0, 4, 0, 0) : new Thickness(0);

        PushHistory(cpuPct, gpuPct);
        if (d.ShowChart)
            RedrawSparklines();
    }

    private static string FormatRate(double kbPerSec)
    {
        if (kbPerSec >= 1024)
            return $"{kbPerSec / 1024.0:F1} MB/s";
        return $"{kbPerSec:F0} KB/s";
    }

    private void PushHistory(double cpuPct, double gpuPct)
    {
        _cpuHist[_histHead] = cpuPct;
        _gpuHist[_histHead] = gpuPct;
        _histHead = (_histHead + 1) % HistoryLength;
    }

    private void RedrawSparklines()
    {
        const double w = 86.0;
        const double h = 28.0;
        var cpuPts = new PointCollection(HistoryLength);
        var gpuPts = new PointCollection(HistoryLength);
        var cpuArea = new PointCollection(HistoryLength + 2) { new(0, 30) };
        var gpuArea = new PointCollection(HistoryLength + 2) { new(0, 30) };

        for (int i = 0; i < HistoryLength; i++)
        {
            int idx = (_histHead + i) % HistoryLength;
            double x = i * (w / (HistoryLength - 1));
            double yCpu = 29.0 - Math.Clamp(_cpuHist[idx], 0, 100) * h / 100.0;
            double yGpu = 29.0 - Math.Clamp(_gpuHist[idx], 0, 100) * h / 100.0;
            var pCpu = new System.Windows.Point(x, yCpu);
            var pGpu = new System.Windows.Point(x, yGpu);
            cpuPts.Add(pCpu);
            gpuPts.Add(pGpu);
            cpuArea.Add(pCpu);
            gpuArea.Add(pGpu);
        }

        cpuArea.Add(new System.Windows.Point(w, 30));
        gpuArea.Add(new System.Windows.Point(w, 30));

        CpuLinePoly.Points = cpuPts;
        GpuLinePoly.Points = gpuPts;
        CpuAreaPoly.Points = cpuArea;
        GpuAreaPoly.Points = gpuArea;
    }

    private void OverlayRoot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_interactive) return;
        _dragging = true;
        _dragMoved = false;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _dragStartLeft = Left;
        _dragStartTop = Top;
        OverlayRoot.CaptureMouse();
        e.Handled = true;
    }

    private void OverlayRoot_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_dragging) return;
        var now = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        double dx = (now.X - _dragStartScreen.X) / Math.Max(0.1, dpi.DpiScaleX);
        double dy = (now.Y - _dragStartScreen.Y) / Math.Max(0.1, dpi.DpiScaleY);
        if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)
            _dragMoved = true;

        if (_dragMoved)
        {
            double minLeft = SystemParameters.VirtualScreenLeft;
            double minTop = SystemParameters.VirtualScreenTop;
            double maxLeft = minLeft + Math.Max(0, SystemParameters.VirtualScreenWidth - Math.Max(ActualWidth, 80));
            double maxTop = minTop + Math.Max(0, SystemParameters.VirtualScreenHeight - Math.Max(ActualHeight, 40));
            Left = Math.Clamp(_dragStartLeft + dx, minLeft, maxLeft);
            Top = Math.Clamp(_dragStartTop + dy, minTop, maxTop);
        }
    }

    private void OverlayRoot_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        OverlayRoot.ReleaseMouseCapture();
        if (_dragMoved)
            PositionChanged?.Invoke(Left, Top);
        else if (!_manualDragBanner)
            ModeCycleRequested?.Invoke();
        e.Handled = true;
    }

    private void OverlayRoot_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_interactive) return;
        ScaleDeltaRequested?.Invoke(e.Delta > 0 ? 10 : -10);
        e.Handled = true;
    }

    private void OverlayRoot_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_interactive) return;
        if (e.ChangedButton == MouseButton.Middle)
        {
            ScaleResetRequested?.Invoke();
            e.Handled = true;
        }
    }
}
