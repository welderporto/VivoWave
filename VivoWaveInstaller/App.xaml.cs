using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wpf.Ui.Appearance;

namespace VivoWaveInstaller;

public partial class App : System.Windows.Application
{
    public const string PayloadResourceName = "VivoWave.payload.zip";

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => string.Equals(a, "--verify-installer", StringComparison.OrdinalIgnoreCase)))
        {
            int code = VerifyPayload();
            Shutdown(code);
            return;
        }

        string? captureArg = e.Args.FirstOrDefault(a =>
            a.StartsWith("--capture-setup-screenshots=", StringComparison.OrdinalIgnoreCase));
        if (captureArg is not null)
        {
            string outDir = captureArg["--capture-setup-screenshots=".Length..].Trim('"');
            int code = CaptureSetupScreenshots(outDir);
            Shutdown(code);
            return;
        }

        bool uninstall = e.Args.Any(a => string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase));
        ApplySystemThemeWithPalette();

        var win = new MainWindow(uninstallMode: uninstall);
        MainWindow = win;
        win.Show();
    }

    public void ApplySystemThemeWithPalette()
    {
        ApplicationThemeManager.ApplySystemTheme();
        var theme = ApplicationThemeManager.GetAppTheme();
        ApplyThemePalette(theme);
    }

    public void ApplyThemePalette(ApplicationTheme theme)
    {
        ApplicationThemeManager.Apply(theme);
        ApplicationAccentColorManager.Apply(System.Windows.Media.Color.FromRgb(14, 165, 233), theme);

        bool isLight = theme == ApplicationTheme.Light;
        Resources["SetupAccentBrush"] = CreateBrush(isLight ? ColorFromRgb(2, 132, 199) : ColorFromRgb(56, 189, 248));
        Resources["SetupAccentBgBrush"] = CreateBrush(isLight ? ColorFromArgb(24, 2, 132, 199) : ColorFromArgb(34, 14, 165, 233));
        Resources["SetupSuccessFgBrush"] = CreateBrush(isLight ? ColorFromRgb(21, 128, 61) : ColorFromRgb(74, 222, 128));
        Resources["SetupSuccessBgBrush"] = CreateBrush(isLight ? ColorFromArgb(24, 22, 163, 74) : ColorFromArgb(32, 22, 163, 74));
        Resources["SetupSuccessBorderBrush"] = CreateBrush(isLight ? ColorFromArgb(90, 22, 163, 74) : ColorFromArgb(105, 22, 163, 74));
        Resources["SetupWarnFgBrush"] = CreateBrush(isLight ? ColorFromRgb(180, 83, 9) : ColorFromRgb(251, 191, 36));
        Resources["SetupWarnBgBrush"] = CreateBrush(isLight ? ColorFromArgb(28, 245, 158, 11) : ColorFromArgb(40, 245, 158, 11));
        Resources["SetupWarnBorderBrush"] = CreateBrush(isLight ? ColorFromArgb(110, 217, 119, 6) : ColorFromArgb(128, 245, 158, 11));
        Resources["SetupPurpleFgBrush"] = CreateBrush(isLight ? ColorFromRgb(126, 34, 206) : ColorFromRgb(192, 132, 252));
        Resources["SetupSelectedCardBgBrush"] = CreateBrush(isLight ? ColorFromArgb(22, 2, 132, 199) : ColorFromArgb(28, 14, 165, 233));
    }

    private static System.Windows.Media.Color ColorFromRgb(byte r, byte g, byte b) =>
        System.Windows.Media.Color.FromRgb(r, g, b);

    private static System.Windows.Media.Color ColorFromArgb(byte a, byte r, byte g, byte b) =>
        System.Windows.Media.Color.FromArgb(a, r, g, b);

    private static SolidColorBrush CreateBrush(System.Windows.Media.Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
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

    private int CaptureSetupScreenshots(string outDir)
    {
        try { AttachConsole(-1); } catch { }
        try
        {
            Directory.CreateDirectory(outDir);

            ApplyThemePalette(ApplicationTheme.Dark);
            var win = new MainWindow(uninstallMode: false, previewMode: true)
            {
                WindowState = WindowState.Normal,
                Width = 780,
                Height = 520,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = 0,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            win.Show();
            PumpEvents(250);

            void SaveShot(string fileName, ApplicationTheme theme, string previewState)
            {
                ApplyThemePalette(theme);
                win.PreparePreviewState(previewState);
                win.WindowState = WindowState.Normal;
                win.Width = 780;
                win.Height = 520;
                win.UpdateLayout();
                PumpEvents(160);

                int w = Math.Max(780, (int)Math.Ceiling(win.ActualWidth));
                int h = Math.Max(520, (int)Math.Ceiling(win.ActualHeight));
                var bgColor = theme == ApplicationTheme.Light
                    ? System.Windows.Media.Color.FromRgb(243, 246, 250)
                    : System.Windows.Media.Color.FromRgb(16, 22, 32);
                var bgBrush = new SolidColorBrush(bgColor);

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
                string filePath = Path.Combine(outDir, fileName);
                using var fs = File.Create(filePath);
                encoder.Save(fs);
            }

            SaveShot("welcome-dark.png", ApplicationTheme.Dark, "Welcome");
            SaveShot("welcome-light.png", ApplicationTheme.Light, "Welcome");
            SaveShot("customize-dark.png", ApplicationTheme.Dark, "Customize");
            SaveShot("setup-terms-dark.png", ApplicationTheme.Dark, "Terms");
            SaveShot("setup-terms-light.png", ApplicationTheme.Light, "Terms");
            SaveShot("anticheat-dark.png", ApplicationTheme.Dark, "AntiCheatQuestion");
            SaveShot("progress-dark.png", ApplicationTheme.Dark, "Installing");
            SaveShot("done-dark.png", ApplicationTheme.Dark, "Done");
            SaveShot("uninstall-dark.png", ApplicationTheme.Dark, "UninstallConfirm");
            SaveShot("unsupported-dark.png", ApplicationTheme.Dark, "UnsupportedDevice");

            win.Close();
            Console.WriteLine($"SETUP_SCREENSHOTS_OK -> {outDir}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"SETUP_SCREENSHOTS_FAIL: {ex}");
            return 1;
        }
    }

    private static int VerifyPayload()
    {
        try { AttachConsole(-1); } catch { }
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName);
            if (stream is null)
            {
                Console.Error.WriteLine("INSTALLER_VERIFY_FAIL: payload.zip embutido não encontrado.");
                return 1;
            }

            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            bool hasExe = zip.Entries.Any(e => e.FullName.Equals("VivoWave.exe", StringComparison.OrdinalIgnoreCase) && e.Length > 0);
            bool hasDll = zip.Entries.Any(e => e.FullName.Equals("VivoWave.dll", StringComparison.OrdinalIgnoreCase) && e.Length > 0);
            bool hasRyzenSmu = zip.Entries.Any(e => e.FullName.Replace('\\', '/').Equals("PawnIO/RyzenSMU.bin", StringComparison.OrdinalIgnoreCase) && e.Length > 0);
            bool hasPawnSetup = zip.Entries.Any(e => e.FullName.Replace('\\', '/').Equals("PawnIO/PawnIO_setup.exe", StringComparison.OrdinalIgnoreCase) && e.Length > 0);

            if (!hasExe || !hasDll)
            {
                Console.Error.WriteLine($"INSTALLER_VERIFY_FAIL: arquivos principais ausentes (Entries={zip.Entries.Count}).");
                return 2;
            }

            if (!hasRyzenSmu || !hasPawnSetup)
            {
                Console.Error.WriteLine($"INSTALLER_VERIFY_FAIL: arquivos PawnIO ausentes (RyzenSMU={hasRyzenSmu}, PawnSetup={hasPawnSetup}).");
                return 4;
            }

            long totalBytes = zip.Entries.Sum(e => e.Length);
            Console.WriteLine($"INSTALLER_VERIFY_OK: Entries={zip.Entries.Count}, UncompressedMB={totalBytes / (1024.0 * 1024.0):F2}, PawnIO=Bundled");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"INSTALLER_VERIFY_FAIL: {ex.Message}");
            return 3;
        }
    }
}
