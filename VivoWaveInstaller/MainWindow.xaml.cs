using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using Path = System.IO.Path;

namespace VivoWaveInstaller;

public partial class MainWindow : FluentWindow
{
    public static readonly string AppVersion = ResolveAppVersion();

    private static string ResolveAppVersion()
    {
        var infoAttr = typeof(MainWindow).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoAttr))
        {
            string clean = infoAttr.Split('+', '-', ' ')[0].Trim();
            if (!string.IsNullOrWhiteSpace(clean))
                return clean;
        }

        var ver = typeof(MainWindow).Assembly.GetName().Version;
        return ver is null
            ? "1.1.0"
            : ver.Build > 0
                ? $"{ver.Major}.{ver.Minor}.{ver.Build}"
                : $"{ver.Major}.{ver.Minor}.0";
    }
    public const string CurrentTermsVersion = "2026-12-09";
    private const long RequiredFreeBytes = 250L * 1024 * 1024;

    private enum SetupState { Welcome, Customize, Terms, AntiCheatQuestion, Installing, Done, UninstallConfirm, Uninstalling, UnsupportedDevice }

    private SetupState _state;
    private bool _cameFromCustomize;
    private string _installedExePath = string.Empty;
    private bool _isAmdCpu = true;
    private string _detectedModel = "Notebook ASUS";
    private DetectedDeviceInfo _deviceInfo = new();
    private string? _existingVersion;
    private string? _existingInstallDir;

    public MainWindow(bool uninstallMode, bool previewMode = false)
    {
        InitializeComponent();

        VersionPillText.Text = $"v{AppVersion}";
        Title = $"Instalador do VivoWave {AppVersion}";

        _existingInstallDir = ShortcutHelper.ReadInstallLocation();
        _existingVersion = ShortcutHelper.ReadInstalledVersion();

        string defaultDir = !string.IsNullOrWhiteSpace(_existingInstallDir) &&
                            !SamePath(_existingInstallDir, ShortcutHelper.GetLegacyInstallDirectory())
            ? _existingInstallDir
            : ShortcutHelper.GetDefaultInstallDirectory();
        InstallDirBox.Text = defaultDir;

        DetectHardwareInfo();
        UpdateModeContext();
        UpdateDiskSpaceInfo(defaultDir);

        if (uninstallMode)
        {
            Title = $"Desinstalar VivoWave {AppVersion}";
            ModeBadgeText.Text = "Desinstalação";
            ModeBadgeBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(40, 239, 68, 68));
            ModeBadgeBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, 248, 113, 113));
            ModeBadgeText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(254, 202, 202));
            SetState(SetupState.UninstallConfirm, animate: false);
        }
        else if (!previewMode && !_deviceInfo.IsAsusDevice)
        {
            PopulateUnsupportedDeviceDetails(_deviceInfo);
            ModeBadgeText.Text = "Não compatível";
            ModeBadgeBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(40, 245, 158, 11));
            ModeBadgeBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(115, 251, 191, 36));
            ModeBadgeText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(254, 243, 199));
            SetState(SetupState.UnsupportedDevice, animate: false);
            _ = DeviceTelemetryReporter.ReportUnsupportedDeviceAsync(_deviceInfo);
        }
        else
        {
            SetState(SetupState.Welcome, animate: false);
            UpdatePrerequisiteBanner();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private static bool IsAsusAcpiDriverInstalled()
    {
        try
        {
            IntPtr h = CreateFileW(@"\\.\ATKACPI", 0xC0000000u, 0x00000003u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
            if (h == new IntPtr(-1))
                return false;
            CloseHandle(h);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void DetectHardwareInfo()
    {
        var info = new DetectedDeviceInfo();

        try
        {
            using var biosKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            info.SystemManufacturer = biosKey?.GetValue("SystemManufacturer")?.ToString()?.Trim() ?? string.Empty;
            info.SystemProductName = biosKey?.GetValue("SystemProductName")?.ToString()?.Trim() ?? string.Empty;
            info.SystemFamily = biosKey?.GetValue("SystemFamily")?.ToString()?.Trim() ?? string.Empty;
            info.BaseBoardManufacturer = biosKey?.GetValue("BaseBoardManufacturer")?.ToString()?.Trim() ?? string.Empty;
            info.BaseBoardProduct = biosKey?.GetValue("BaseBoardProduct")?.ToString()?.Trim() ?? string.Empty;
            info.BiosVersion = biosKey?.GetValue("BIOSVersion")?.ToString()?.Trim() ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(info.SystemProductName) &&
                !info.SystemProductName.Contains("System Product", StringComparison.OrdinalIgnoreCase))
            {
                string cleanProd = info.SystemProductName
                    .Replace("Vivobook_ASUSLaptop ", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("Zenbook_ASUSLaptop ", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("ASUS Vivobook ", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("ASUSTeK COMPUTER INC. ", "", StringComparison.OrdinalIgnoreCase)
                    .Trim();
                int us = cleanProd.IndexOf('_');
                if (us > 0) cleanProd = cleanProd[..us];

                _detectedModel = (!string.IsNullOrWhiteSpace(info.SystemManufacturer) &&
                                  info.SystemManufacturer.Contains("ASUS", StringComparison.OrdinalIgnoreCase))
                    ? $"ASUS {cleanProd}"
                    : cleanProd;
            }
        }
        catch { }

        try
        {
            using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string vendor = cpuKey?.GetValue("VendorIdentifier")?.ToString() ?? string.Empty;
            string name = cpuKey?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? string.Empty;
            info.CpuName = name;

            if (vendor.Contains("Intel", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            {
                _isAmdCpu = false;
            }
            else if (vendor.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
                     name.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
                     name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase))
            {
                _isAmdCpu = true;
            }
        }
        catch { }

        info.IsAmdCpu = _isAmdCpu;
        info.DisplayModel = _detectedModel;
        info.IsAsusDevice =
            ContainsAsusBrand(info.SystemManufacturer) ||
            ContainsAsusBrand(info.BaseBoardManufacturer) ||
            ContainsAsusLine(info.SystemProductName) ||
            ContainsAsusLine(info.SystemFamily) ||
            IsAsusAcpiDriverInstalled();

        _deviceInfo = info;
        ChipModelText.Text = _detectedModel;
    }

    private static bool ContainsAsusBrand(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        (value.Contains("ASUS", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("ASUSTeK", StringComparison.OrdinalIgnoreCase));

    private static bool ContainsAsusLine(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        (value.Contains("ASUS", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("Vivobook", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("Zenbook", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("ROG ", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("TUF Gaming", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("ExpertBook", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("ProArt", StringComparison.OrdinalIgnoreCase));

    private void PopulateUnsupportedDeviceDetails(DetectedDeviceInfo info)
    {
        string mfg = string.IsNullOrWhiteSpace(info.SystemManufacturer) ? "Não informado" : info.SystemManufacturer;
        string model = string.IsNullOrWhiteSpace(info.SystemProductName) ? "Não informado" : info.SystemProductName;
        string board = string.IsNullOrWhiteSpace(info.BaseBoardManufacturer) && string.IsNullOrWhiteSpace(info.BaseBoardProduct)
            ? "Não informado"
            : $"{info.BaseBoardManufacturer} {info.BaseBoardProduct}".Trim();
        string cpu = string.IsNullOrWhiteSpace(info.CpuName) ? "Não informado" : info.CpuName;

        UnsupportedManufacturerText.Text = $"Fabricante: {mfg}";
        UnsupportedModelText.Text = $"Modelo do sistema: {model}";
        UnsupportedBoardText.Text = $"Placa-mãe: {board}";
        UnsupportedCpuText.Text = $"Processador: {cpu}";
    }

    private void UpdateModeContext()
    {
        bool hasExisting = !string.IsNullOrWhiteSpace(_existingInstallDir) && Directory.Exists(_existingInstallDir);
        if (hasExisting)
        {
            if (!string.IsNullOrWhiteSpace(_existingVersion) &&
                !string.Equals(_existingVersion, AppVersion, StringComparison.OrdinalIgnoreCase))
            {
                ModeBadgeText.Text = $"Atualizar v{_existingVersion} -> v{AppVersion}";
                WelcomeTitleText.Text = $"Atualize para o VivoWave {AppVersion}";
                WelcomeSubtitleText.Text = $"Detectamos a versão {_existingVersion} instalada. Suas regras e perfis serão preservados.";
            }
            else
            {
                ModeBadgeText.Text = $"Reinstalar v{AppVersion}";
                WelcomeTitleText.Text = $"Reparar ou reinstalar VivoWave {AppVersion}";
                WelcomeSubtitleText.Text = "A instalação existente será atualizada mantendo suas configurações salvas.";
            }
        }
        else
        {
            ModeBadgeText.Text = $"Nova instalação · v{AppVersion}";
            WelcomeTitleText.Text = $"Instalar o VivoWave {AppVersion}";
            WelcomeSubtitleText.Text = "Central leve em Windows 11 para notebooks ASUS compatíveis com MyASUS.";
        }
    }

    private void UpdateDiskSpaceInfo(string dir)
    {
        WelcomeDestPathText.Text = string.IsNullOrWhiteSpace(dir) ? "Pasta não selecionada" : dir.Trim();

        try
        {
            string full = Path.GetFullPath(dir.Trim());
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    double freeGb = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    bool enough = drive.AvailableFreeSpace >= RequiredFreeBytes;
                    DiskSpaceDetailText.Text = $"Disponível em {root.TrimEnd('\\')}: {freeGb:F1} GB · Necessário: ~195 MB";
                    ChipDiskText.Text = enough ? $"Livre: {freeGb:F0} GB" : "Espaço insuficiente";
                    ChipDiskDot.SetResourceReference(
                        Shape.FillProperty,
                        enough ? "SetupSuccessFgBrush" : "SetupWarnFgBrush");
                    return;
                }
            }
        }
        catch { }

        DiskSpaceDetailText.Text = "Espaço necessário estimado: ~195 MB";
        ChipDiskText.Text = "Espaço livre OK";
    }

    private void UpdatePrerequisiteBanner()
    {
        bool hasAsusDriver = IsAsusAcpiDriverInstalled();
        ChipAtkText.Text = hasAsusDriver ? "ASUS ATKACPI detectado" : "ASUS ATKACPI ausente";
        ChipAtkAcpi.SetResourceReference(Border.BackgroundProperty, hasAsusDriver ? "SetupSuccessBgBrush" : "SetupWarnBgBrush");
        ChipAtkAcpi.SetResourceReference(Border.BorderBrushProperty, hasAsusDriver ? "SetupSuccessBorderBrush" : "SetupWarnBorderBrush");
        ChipAtkDot.SetResourceReference(Shape.FillProperty, hasAsusDriver ? "SetupSuccessFgBrush" : "SetupWarnFgBrush");
        ChipAtkText.SetResourceReference(TextBlock.ForegroundProperty, hasAsusDriver ? "SetupSuccessFgBrush" : "SetupWarnFgBrush");

        AsusDriverWarningCard.Visibility = hasAsusDriver ? Visibility.Collapsed : Visibility.Visible;
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    private void OpenAsusDriverSite_Click(object sender, RoutedEventArgs e) =>
        OpenUrl("https://www.asus.com/br/support/download-center/");

    private void OpenMyAsusStore_Click(object sender, RoutedEventArgs e) =>
        OpenUrl("https://www.microsoft.com/store/apps/9N7R5S6B0ZZH");

    private void RecheckAsusDriver_Click(object sender, RoutedEventArgs e) =>
        UpdatePrerequisiteBanner();

    private void SetState(SetupState next, bool animate = true)
    {
        _state = next;

        PanelWelcome.Visibility = next == SetupState.Welcome ? Visibility.Visible : Visibility.Collapsed;
        PanelCustomize.Visibility = next == SetupState.Customize ? Visibility.Visible : Visibility.Collapsed;
        PanelTerms.Visibility = next == SetupState.Terms ? Visibility.Visible : Visibility.Collapsed;
        PanelAntiCheat.Visibility = next == SetupState.AntiCheatQuestion ? Visibility.Visible : Visibility.Collapsed;
        PanelProgress.Visibility = (next == SetupState.Installing || next == SetupState.Uninstalling) ? Visibility.Visible : Visibility.Collapsed;
        PanelDone.Visibility = next == SetupState.Done ? Visibility.Visible : Visibility.Collapsed;
        PanelUninstall.Visibility = next == SetupState.UninstallConfirm ? Visibility.Visible : Visibility.Collapsed;
        PanelUnsupportedDevice.Visibility = next == SetupState.UnsupportedDevice ? Visibility.Visible : Visibility.Collapsed;

        ProgressErrorText.Visibility = Visibility.Collapsed;

        switch (next)
        {
            case SetupState.Welcome:
                LeftSecondaryBtn.Visibility = Visibility.Visible;
                LeftSecondaryBtn.IsEnabled = true;
                LeftSecondaryBtn.Content = "Personalizar";
                CancelBtn.Visibility = Visibility.Visible;
                CancelBtn.IsEnabled = true;
                PrimaryBtn.Visibility = Visibility.Visible;
                PrimaryBtn.IsEnabled = true;
                PrimaryBtn.Content = "Avançar";
                break;

            case SetupState.Customize:
                LeftSecondaryBtn.Visibility = Visibility.Visible;
                LeftSecondaryBtn.IsEnabled = true;
                LeftSecondaryBtn.Content = "Voltar";
                CancelBtn.Visibility = Visibility.Visible;
                CancelBtn.IsEnabled = true;
                PrimaryBtn.Visibility = Visibility.Visible;
                PrimaryBtn.IsEnabled = true;
                PrimaryBtn.Content = "Avançar";
                break;

            case SetupState.Terms:
                LeftSecondaryBtn.Visibility = Visibility.Visible;
                LeftSecondaryBtn.IsEnabled = true;
                LeftSecondaryBtn.Content = "Voltar";
                CancelBtn.Visibility = Visibility.Visible;
                CancelBtn.IsEnabled = true;
                PrimaryBtn.Visibility = Visibility.Visible;
                PrimaryBtn.IsEnabled = InstallerAcceptTermsCheck.IsChecked == true;
                PrimaryBtn.Content = _isAmdCpu ? "Avançar" : "Instalar agora";
                break;

            case SetupState.AntiCheatQuestion:
                LeftSecondaryBtn.Visibility = Visibility.Visible;
                LeftSecondaryBtn.IsEnabled = true;
                LeftSecondaryBtn.Content = "Voltar";
                CancelBtn.Visibility = Visibility.Visible;
                CancelBtn.IsEnabled = true;
                PrimaryBtn.Visibility = Visibility.Visible;
                PrimaryBtn.IsEnabled = true;
                PrimaryBtn.Content = "Instalar agora";
                UpdateAntiCheatCardStyles();
                break;

            case SetupState.Installing:
            case SetupState.Uninstalling:
                LeftSecondaryBtn.Visibility = Visibility.Collapsed;
                CancelBtn.Visibility = Visibility.Visible;
                CancelBtn.IsEnabled = false;
                PrimaryBtn.Visibility = Visibility.Visible;
                PrimaryBtn.IsEnabled = false;
                break;

            case SetupState.Done:
                LeftSecondaryBtn.Visibility = Visibility.Collapsed;
                CancelBtn.Visibility = Visibility.Collapsed;
                PrimaryBtn.Visibility = Visibility.Visible;
                PrimaryBtn.IsEnabled = true;
                PrimaryBtn.Content = "Concluir";
                break;

            case SetupState.UninstallConfirm:
                LeftSecondaryBtn.Visibility = Visibility.Collapsed;
                CancelBtn.Visibility = Visibility.Visible;
                CancelBtn.IsEnabled = true;
                PrimaryBtn.Visibility = Visibility.Visible;
                PrimaryBtn.IsEnabled = true;
                PrimaryBtn.Content = "Desinstalar agora";
                break;

            case SetupState.UnsupportedDevice:
                LeftSecondaryBtn.Visibility = Visibility.Collapsed;
                CancelBtn.Visibility = Visibility.Collapsed;
                PrimaryBtn.Visibility = Visibility.Visible;
                PrimaryBtn.IsEnabled = true;
                PrimaryBtn.Content = "Fechar";
                break;
        }

        UpdateStepper();
        if (animate) AnimateStageTransition();
    }

    private void AnimateStageTransition()
    {
        try
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
            var slide = new DoubleAnimation(14.0, 0.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
            StageContainer.BeginAnimation(OpacityProperty, fade);
            StageTranslate.BeginAnimation(TranslateTransform.XProperty, slide);
        }
        catch { }
    }

    private void UpdateStepper()
    {
        if (_state == SetupState.UnsupportedDevice)
        {
            Step1TitleText.Text = "Verificação";
            Step1SubText.Text = "Hardware não compatível";
            StepTermsRow.Visibility = Visibility.Collapsed;
            Step2Row.Visibility = Visibility.Collapsed;
            Step3Row.Visibility = Visibility.Collapsed;
            Step4Row.Visibility = Visibility.Collapsed;
            SetStepVisual(Step1Circle, Step1NumText, Step1TitleText, Step1SubText, "!", true, false);
            return;
        }

        Step3Row.Visibility = Visibility.Visible;
        Step4Row.Visibility = Visibility.Visible;

        bool uninstallFlow = _state is SetupState.UninstallConfirm or SetupState.Uninstalling ||
                             (ModeBadgeText.Text == "Desinstalação" && _state == SetupState.Done);

        if (uninstallFlow)
        {
            Step1TitleText.Text = "Confirmar remoção";
            Step1SubText.Text = "Opções de limpeza";
            StepTermsRow.Visibility = Visibility.Collapsed;
            Step2Row.Visibility = Visibility.Collapsed;
            Step3Row.Visibility = Visibility.Visible;
            Step3NumText.Text = "2";
            Step3TitleText.Text = "Desinstalação";
            Step3SubText.Text = "Removendo pasta e atalhos";
            Step4NumText.Text = "3";
            Step4TitleText.Text = "Finalizado";
            Step4SubText.Text = "Sistema limpo";

            int activeIdx = _state switch
            {
                SetupState.UninstallConfirm => 1,
                SetupState.Uninstalling => 3,
                _ => 4
            };
            SetStepVisual(Step1Circle, Step1NumText, Step1TitleText, Step1SubText, "1", activeIdx == 1, activeIdx > 1);
            SetStepVisual(Step3Circle, Step3NumText, Step3TitleText, Step3SubText, "2", activeIdx == 3, activeIdx > 3);
            SetStepVisual(Step4Circle, Step4NumText, Step4TitleText, Step4SubText, "3", activeIdx == 4, false);
            return;
        }

        Step1TitleText.Text = "Boas-vindas";
        Step1SubText.Text = "Visão geral e requisitos";
        StepTermsRow.Visibility = Visibility.Visible;
        StepTermsTitleText.Text = "Termos e Privacidade";
        StepTermsSubText.Text = "Uso e diagnóstico anônimo";

        if (_isAmdCpu)
        {
            Step2Row.Visibility = Visibility.Visible;
            Step2NumText.Text = "3";
            Step3NumText.Text = "4";
            Step4NumText.Text = "5";
        }
        else
        {
            Step2Row.Visibility = Visibility.Collapsed;
            Step3NumText.Text = "3";
            Step4NumText.Text = "4";
        }

        Step3TitleText.Text = "Instalação";
        Step3SubText.Text = "Cópia e atalhos do app";
        Step4TitleText.Text = "Concluído";
        Step4SubText.Text = "Pronto para uso";

        int current = _state switch
        {
            SetupState.Welcome or SetupState.Customize => 1,
            SetupState.Terms => 2,
            SetupState.AntiCheatQuestion => 3,
            SetupState.Installing => _isAmdCpu ? 4 : 3,
            SetupState.Done => _isAmdCpu ? 5 : 4,
            _ => 1
        };

        SetStepVisual(Step1Circle, Step1NumText, Step1TitleText, Step1SubText, "1", current == 1, current > 1);
        SetStepVisual(StepTermsCircle, StepTermsNumText, StepTermsTitleText, StepTermsSubText, "2", current == 2, current > 2);
        if (_isAmdCpu)
            SetStepVisual(Step2Circle, Step2NumText, Step2TitleText, Step2SubText, "3", current == 3, current > 3);
        int installStep = _isAmdCpu ? 4 : 3;
        int doneStep = _isAmdCpu ? 5 : 4;
        SetStepVisual(Step3Circle, Step3NumText, Step3TitleText, Step3SubText, installStep.ToString(), current == installStep, current > installStep);
        SetStepVisual(Step4Circle, Step4NumText, Step4TitleText, Step4SubText, doneStep.ToString(), current == doneStep, false);
    }

    private static void SetStepVisual(
        Border circle,
        TextBlock numText,
        TextBlock titleText,
        TextBlock subText,
        string numberLabel,
        bool isCurrent,
        bool isDone)
    {
        if (isDone)
        {
            circle.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74));
            circle.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(74, 222, 128));
            numText.Text = "✓";
            numText.Foreground = System.Windows.Media.Brushes.White;
            titleText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(226, 232, 240));
            subText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
        }
        else if (isCurrent)
        {
            circle.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 165, 233));
            circle.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            numText.Text = numberLabel;
            numText.Foreground = System.Windows.Media.Brushes.White;
            titleText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 250, 252));
            subText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(186, 230, 253));
        }
        else
        {
            circle.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 42, 66));
            circle.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85));
            numText.Text = numberLabel;
            numText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
            titleText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
            subText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139));
        }
    }

    private void SetProgressChecklistStep(int activeStep)
    {
        void ApplyRow(Ellipse dot, TextBlock label, int idx)
        {
            if (idx < activeStep)
            {
                dot.Opacity = 1.0;
                dot.SetResourceReference(Shape.FillProperty, "SetupSuccessFgBrush");
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
                label.FontWeight = FontWeights.Normal;
            }
            else if (idx == activeStep)
            {
                dot.Opacity = 1.0;
                dot.SetResourceReference(Shape.FillProperty, "SetupAccentBrush");
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
                label.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                dot.Opacity = 0.4;
                dot.SetResourceReference(Shape.FillProperty, "TextFillColorSecondaryBrush");
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                label.FontWeight = FontWeights.Normal;
            }
        }

        ApplyRow(SubStep1Dot, SubStep1Text, 1);
        ApplyRow(SubStep2Dot, SubStep2Text, 2);
        ApplyRow(SubStep3Dot, SubStep3Text, 3);
        ApplyRow(SubStep4Dot, SubStep4Text, 4);
    }

    private void OpenCustomize_Click(object sender, RoutedEventArgs e)
    {
        if (_state == SetupState.Welcome)
            SetState(SetupState.Customize);
    }

    private void BrowseDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Escolha a pasta onde o VivoWave será instalado"
        };
        if (!string.IsNullOrWhiteSpace(InstallDirBox.Text) && Directory.Exists(InstallDirBox.Text))
            dlg.InitialDirectory = InstallDirBox.Text;

        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            InstallDirBox.Text = string.Equals(System.IO.Path.GetFileName(dlg.FolderName), "VivoWave", StringComparison.OrdinalIgnoreCase)
                ? dlg.FolderName
                : System.IO.Path.Combine(dlg.FolderName, "VivoWave");
        }
    }

    private void InstallDirBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateDiskSpaceInfo(InstallDirBox.Text);
    }

    private void CardNoAntiCheat_Click(object sender, MouseButtonEventArgs e)
    {
        RadioNoAntiCheat.IsChecked = true;
    }

    private void CardHasAntiCheat_Click(object sender, MouseButtonEventArgs e)
    {
        RadioHasAntiCheat.IsChecked = true;
    }

    private void AntiCheatOption_Changed(object sender, RoutedEventArgs e)
    {
        UpdateAntiCheatCardStyles();
    }

    private void UpdateAntiCheatCardStyles()
    {
        if (CardNoAntiCheat is null || CardHasAntiCheat is null) return;
        bool installPawn = RadioNoAntiCheat.IsChecked == true;

        CardNoAntiCheat.SetResourceReference(Border.BackgroundProperty, installPawn ? "SetupSelectedCardBgBrush" : "CardBackgroundFillColorDefaultBrush");
        CardNoAntiCheat.SetResourceReference(Border.BorderBrushProperty, installPawn ? "SetupAccentBrush" : "CardStrokeColorDefaultBrush");

        CardHasAntiCheat.SetResourceReference(Border.BackgroundProperty, !installPawn ? "SetupSelectedCardBgBrush" : "CardBackgroundFillColorDefaultBrush");
        CardHasAntiCheat.SetResourceReference(Border.BorderBrushProperty, !installPawn ? "SetupAccentBrush" : "CardStrokeColorDefaultBrush");
    }

    private void InstallerAcceptTermsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_state == SetupState.Terms && PrimaryBtn is not null)
            PrimaryBtn.IsEnabled = InstallerAcceptTermsCheck.IsChecked == true;
    }

    private void LeftSecondary_Click(object sender, RoutedEventArgs e)
    {
        if (_state == SetupState.Welcome)
            SetState(SetupState.Customize);
        else if (_state == SetupState.Customize)
            SetState(SetupState.Welcome);
        else if (_state == SetupState.Terms)
            SetState(_cameFromCustomize ? SetupState.Customize : SetupState.Welcome);
        else if (_state == SetupState.AntiCheatQuestion)
            SetState(SetupState.Terms);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private async void Primary_Click(object sender, RoutedEventArgs e)
    {
        switch (_state)
        {
            case SetupState.Welcome:
                _cameFromCustomize = false;
                SetState(SetupState.Terms);
                break;

            case SetupState.Customize:
                _cameFromCustomize = true;
                SetState(SetupState.Terms);
                break;

            case SetupState.Terms:
                if (InstallerAcceptTermsCheck.IsChecked != true)
                    return;
                if (_isAmdCpu)
                    SetState(SetupState.AntiCheatQuestion);
                else
                    await RunInstallAsync();
                break;

            case SetupState.AntiCheatQuestion:
                await RunInstallAsync();
                break;

            case SetupState.UninstallConfirm:
                await RunUninstallAsync();
                break;

            case SetupState.UnsupportedDevice:
                Close();
                break;

            case SetupState.Done:
                if (DoneLaunchCheck.Visibility == Visibility.Visible &&
                    DoneLaunchCheck.IsChecked == true &&
                    !string.IsNullOrWhiteSpace(_installedExePath) &&
                    File.Exists(_installedExePath))
                {
                    Process.Start(new ProcessStartInfo(_installedExePath) { UseShellExecute = true });
                }
                Close();
                break;
        }
    }

    private async Task RunInstallAsync()
    {
        if (!_deviceInfo.IsAsusDevice)
            return;

        string targetDir = InstallDirBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(targetDir))
            return;

        bool createDesktop = DesktopShortcutCheck.IsChecked == true;
        bool createStartMenu = StartMenuShortcutCheck.IsChecked == true;
        bool launchAfter = LaunchAfterCheck.IsChecked == true;
        bool allowDiagnostics = InstallerAllowDiagnosticsCheck.IsChecked == true;
        bool installPawnIo = _isAmdCpu && RadioNoAntiCheat.IsChecked == true;
        bool isUpdatingExisting = false;
        string pawnNote = string.Empty;

        ProgressChecklistCard.Visibility = Visibility.Visible;
        SubStep1Text.Text = "Encerrando instâncias em execução";
        SubStep2Text.Text = "Extraindo arquivos e recursos do VivoWave";
        SubStep3Text.Text = "Criando atalhos e registro no Windows";
        SubStep4Text.Text = _isAmdCpu ? "Configurando driver PawnIO e permissões" : "Finalizando configuração do sistema";

        SetState(SetupState.Installing);
        ProgressTitleText.Text = "Instalando o VivoWave...";
        ProgressStepText.Text = "Verificando instâncias em execução...";
        InstallProgressBar.Value = 5;
        ProgressPercentText.Text = "5%";
        SetProgressChecklistStep(1);

        try
        {
            await Task.Run(() =>
            {
                targetDir = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(targetDir));
                if (System.IO.Path.GetDirectoryName(targetDir) is null)
                    throw new InvalidOperationException("Escolha uma pasta exclusiva para o VivoWave.");
                EnsureRegularPath(targetDir);

                WaitForRunningAppToExit();

                string legacyDir = ShortcutHelper.GetLegacyInstallDirectory();
                var registeredDir = ShortcutHelper.ReadInstallLocation();
                foreach (var oldCandidate in new[] { registeredDir, legacyDir })
                {
                    if (string.IsNullOrWhiteSpace(oldCandidate)) continue;
                    string cleanOld = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(oldCandidate));
                    if (!SamePath(cleanOld, targetDir) && Directory.Exists(cleanOld) && IsExistingVivoWaveFolder(cleanOld))
                    {
                        EnsureRegularPath(cleanOld);
                        Directory.Delete(cleanOld, recursive: true);
                        isUpdatingExisting = true;
                    }
                }
                ShortcutHelper.RemoveLegacyStartMenuShortcuts();

                isUpdatingExisting = isUpdatingExisting
                    || (registeredDir is not null && SamePath(registeredDir, targetDir))
                    || (Directory.Exists(targetDir) && IsExistingVivoWaveFolder(targetDir));

                if (!isUpdatingExisting && Directory.Exists(targetDir) && Directory.EnumerateFileSystemEntries(targetDir).Any())
                    throw new InvalidOperationException("Escolha uma pasta vazia ou a pasta de uma instalação existente do VivoWave.");

                Dispatcher.BeginInvoke(() => SetProgressChecklistStep(2));
                long totalBytes = InstallFiles(targetDir, newInstallation: !isUpdatingExisting);

                Dispatcher.BeginInvoke(() =>
                {
                    InstallProgressBar.Value = 88;
                    ProgressPercentText.Text = "88%";
                    ProgressStepText.Text = "Registrando instalação e criando atalhos...";
                    SetProgressChecklistStep(3);
                });

                string exePath = System.IO.Path.Combine(targetDir, "VivoWave.exe");
                string uninstallExe = System.IO.Path.Combine(targetDir, "Uninstall.exe");
                ShortcutHelper.RegisterUninstallEntry(targetDir, exePath, uninstallExe, totalBytes);

                if (createDesktop)
                    ShortcutHelper.CreateShortcut(ShortcutHelper.GetDesktopShortcutPath(), exePath, targetDir, "VivoWave — Central de Controle para Notebooks ASUS");

                if (createStartMenu)
                {
                    string smFolder = ShortcutHelper.GetStartMenuFolderPath();
                    ShortcutHelper.CreateShortcut(System.IO.Path.Combine(smFolder, "VivoWave.lnk"), exePath, targetDir, "VivoWave — Central de Controle para Notebooks ASUS");
                    ShortcutHelper.CreateShortcut(System.IO.Path.Combine(smFolder, "Desinstalar VivoWave.lnk"), uninstallExe, targetDir, "Desinstalar VivoWave", "--uninstall");
                }

                Dispatcher.BeginInvoke(() =>
                {
                    InstallProgressBar.Value = 93;
                    ProgressPercentText.Text = "93%";
                    ProgressStepText.Text = _isAmdCpu ? "Configurando módulos Ryzen / PawnIO..." : "Concluindo preparação do ambiente...";
                    SetProgressChecklistStep(4);
                });

                string bundledBin = System.IO.Path.Combine(targetDir, "PawnIO", "RyzenSMU.bin");
                string localPawnDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VivoWave", "PawnIO");
                string localBin = System.IO.Path.Combine(localPawnDir, "RyzenSMU.bin");
                if (File.Exists(bundledBin) && !File.Exists(localBin))
                {
                    Directory.CreateDirectory(localPawnDir);
                    File.Copy(bundledBin, localBin, overwrite: true);
                }

                if (!_isAmdCpu)
                {
                    pawnNote = "Processador não-AMD detectado: o driver PawnIO foi ignorado automaticamente por não ser necessário neste modelo.";
                }
                else if (installPawnIo)
                {
                    if (!IsPawnIoInstalled())
                    {
                        string bundledSetup = System.IO.Path.Combine(targetDir, "PawnIO", "PawnIO_setup.exe");
                        if (File.Exists(bundledSetup))
                        {
                            Dispatcher.BeginInvoke(() =>
                            {
                                InstallProgressBar.Value = 95;
                                ProgressPercentText.Text = "95%";
                                ProgressStepText.Text = "Instalando driver assinado PawnIO em segundo plano (confirme o UAC se solicitado)...";
                            });
                            try
                            {
                                using var p = Process.Start(new ProcessStartInfo
                                {
                                    FileName = bundledSetup,
                                    Arguments = "-install -silent",
                                    UseShellExecute = true
                                });
                                p?.WaitForExit();
                            }
                            catch (Win32Exception) { }
                        }
                    }

                    if (IsPawnIoInstalled())
                    {
                        TryEnablePawnIoConfig();
                        pawnNote = "Driver PawnIO instalado e pronto para leitura avançada de energia/temperatura.";
                    }
                    else
                    {
                        pawnNote = "Driver PawnIO não foi instalado agora (você pode instalá-lo depois na aba Processador).";
                    }
                }
                else
                {
                    pawnNote = "Driver PawnIO não instalado (compatível com anti-cheat FACEIT). Você pode instalá-lo depois em 1 clique na aba Processador.";
                }

                TrySaveTermsAcceptanceConfig(allowDiagnostics);

                _installedExePath = exePath;
            });

            InstallProgressBar.Value = 100;
            ProgressPercentText.Text = "100%";
            SetProgressChecklistStep(5);
            DoneTitleText.Text = isUpdatingExisting ? $"VivoWave {AppVersion} atualizado com sucesso!" : $"VivoWave {AppVersion} instalado com sucesso!";
            DoneDescText.Text = $"Pasta de instalação:\n{targetDir}\n\n{pawnNote}";

            DoneLaunchCheck.Visibility = launchAfter && File.Exists(_installedExePath) ? Visibility.Visible : Visibility.Collapsed;
            DoneLaunchCheck.IsChecked = true;
            SetState(SetupState.Done);
        }
        catch (Exception ex)
        {
            ProgressStepText.Text = "Falha durante a instalação.";
            ProgressErrorText.Text = ex.Message;
            ProgressErrorText.Visibility = Visibility.Visible;
            CancelBtn.IsEnabled = true;
            PrimaryBtn.IsEnabled = true;
            PrimaryBtn.Content = "Tentar novamente";
            _state = _isAmdCpu ? SetupState.AntiCheatQuestion : SetupState.Terms;
        }
    }

    private static bool IsExistingVivoWaveFolder(string dir) =>
        File.Exists(System.IO.Path.Combine(dir, "VivoWave.exe")) ||
        File.Exists(System.IO.Path.Combine(dir, "VivoWave.dll")) ||
        File.Exists(System.IO.Path.Combine(dir, "Uninstall.exe")) ||
        string.Equals(System.IO.Path.GetFileName(dir), "VivoWave", StringComparison.OrdinalIgnoreCase);

    private static bool IsPawnIoInstalled()
    {
        try
        {
            if (Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO") is not null)
                return true;
            if (Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO") is not null)
                return true;
            if (Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO") is not null)
                return true;
        }
        catch { }
        return false;
    }

    private static void TryEnablePawnIoConfig()
    {
        try
        {
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VivoWave");
            string path = System.IO.Path.Combine(dir, "config.json");
            Directory.CreateDirectory(dir);
            JsonObject root;
            if (File.Exists(path))
            {
                var parsed = JsonNode.Parse(File.ReadAllText(path));
                root = parsed as JsonObject ?? new JsonObject();
            }
            else
            {
                root = new JsonObject();
            }
            root["EnablePawnIoOptional"] = true;
            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static void TrySaveTermsAcceptanceConfig(bool allowDiagnostics)
    {
        try
        {
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VivoWave");
            string path = System.IO.Path.Combine(dir, "config.json");
            Directory.CreateDirectory(dir);
            JsonObject root;
            if (File.Exists(path))
            {
                var parsed = JsonNode.Parse(File.ReadAllText(path));
                root = parsed as JsonObject ?? new JsonObject();
            }
            else
            {
                root = new JsonObject();
            }

            string? existingId = root["AnonymousInstallationId"]?.GetValue<string>();
            if (!Guid.TryParse(existingId, out var parsedGuid) || parsedGuid == Guid.Empty)
                root["AnonymousInstallationId"] = Guid.NewGuid().ToString();

            root["TermsAccepted"] = true;
            root["TermsAcceptedVersion"] = CurrentTermsVersion;
            root["TermsAcceptedAtUtc"] = DateTime.UtcNow.ToString("O");
            root["CloudDiagnosticsEnabled"] = allowDiagnostics;
            root["LastKnownLatestVersion"] = string.Empty;
            root["LastKnownReleaseUrl"] = string.Empty;
            root["LastKnownSetupUrl"] = string.Empty;

            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private long InstallFiles(string targetDir, bool newInstallation)
    {
        string output = newInstallation ? $"{targetDir}.setup-{Guid.NewGuid():N}" : targetDir;
        Directory.CreateDirectory(output);
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(App.PayloadResourceName)
                ?? throw new InvalidOperationException("Pacote interno de instalação não encontrado.");
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var entries = zip.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name)).ToArray();
            long totalBytes = 0;

            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                string file = GetPayloadPath(output, entry.FullName);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                entry.ExtractToFile(file, overwrite: !newInstallation);
                totalBytes += entry.Length;

                int percent = 10 + (int)((i + 1) * 75.0 / entries.Length);
                Dispatcher.BeginInvoke(() =>
                {
                    InstallProgressBar.Value = percent;
                    ProgressPercentText.Text = $"{percent}%";
                    ProgressStepText.Text = $"Extraindo {entry.Name} ({percent}%)...";
                });
            }

            if (!File.Exists(System.IO.Path.Combine(output, "VivoWave.exe")))
                throw new InvalidDataException("O pacote não contém o VivoWave.exe.");

            string uninstallExe = GetPayloadPath(output, "Uninstall.exe");
            string selfExe = Environment.ProcessPath ?? throw new IOException("Não encontrei o executável do instalador.");
            if (!SamePath(selfExe, uninstallExe)) File.Copy(selfExe, uninstallExe, overwrite: !newInstallation);

            if (newInstallation)
            {
                EnsureRegularPath(targetDir);
                if (Directory.Exists(targetDir)) Directory.Delete(targetDir);
                Directory.Move(output, targetDir);
            }
            return totalBytes;
        }
        finally
        {
            if (newInstallation && Directory.Exists(output)) Directory.Delete(output, recursive: true);
        }
    }

    private async Task RunUninstallAsync()
    {
        bool removeData = RemoveUserDataCheck.IsChecked == true;
        ModeBadgeText.Text = "Desinstalação";
        ProgressChecklistCard.Visibility = Visibility.Collapsed;
        SetState(SetupState.Uninstalling);
        ProgressTitleText.Text = "Desinstalando o VivoWave...";
        ProgressStepText.Text = "Encerrando aplicativo e removendo atalhos...";
        InstallProgressBar.Value = 25;
        ProgressPercentText.Text = "25%";

        try
        {
            await Task.Run(() =>
            {
                string registeredDir = ShortcutHelper.ReadInstallLocation()
                    ?? throw new InvalidOperationException("Não encontrei a instalação registrada do VivoWave.");
                string installDir = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(registeredDir));
                string uninstallExe = System.IO.Path.Combine(installDir, "Uninstall.exe");
                if (System.IO.Path.GetDirectoryName(installDir) is null || Environment.ProcessPath is not string currentExe ||
                    !SamePath(uninstallExe, currentExe))
                    throw new InvalidOperationException("Abra o desinstalador da instalação registrada pelo menu Aplicativos do Windows.");
                EnsureRegularPath(installDir);
                WaitForRunningAppToExit();

                Dispatcher.BeginInvoke(() =>
                {
                    InstallProgressBar.Value = 65;
                    ProgressPercentText.Text = "65%";
                    ProgressStepText.Text = "Removendo pasta e arquivos do VivoWave...";
                });

                if (Directory.Exists(installDir))
                {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(installDir).ToArray())
                    {
                        EnsureRegularPath(entry);
                        if (SamePath(entry, uninstallExe)) continue;
                        try
                        {
                            if (Directory.Exists(entry))
                                Directory.Delete(entry, recursive: true);
                            else
                                File.Delete(entry);
                        }
                        catch (DirectoryNotFoundException) { }
                        catch (FileNotFoundException) { }
                    }
                }

                if (removeData)
                {
                    foreach (var dataDir in new[]
                    {
                        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VivoWave"),
                        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VivoWave")
                    })
                    {
                        EnsureRegularPath(dataDir);
                        if (Directory.Exists(dataDir))
                            Directory.Delete(dataDir, recursive: true);
                    }
                }

                ShortcutHelper.RemoveShortcutsAndRegistry();
                RemoveUninstallerAfterExit(uninstallExe);
            });

            InstallProgressBar.Value = 100;
            ProgressPercentText.Text = "100%";
            _installedExePath = string.Empty;
            DoneLaunchCheck.Visibility = Visibility.Collapsed;
            DoneTitleText.Text = "VivoWave desinstalado";
            DoneDescText.Text = "O aplicativo, a pasta de instalação e os atalhos foram removidos. Clique em Concluir para fechar.";
            SetState(SetupState.Done);
        }
        catch (Exception ex)
        {
            ProgressStepText.Text = "A desinstalação não foi concluída.";
            ProgressErrorText.Text = ex.Message;
            ProgressErrorText.Visibility = Visibility.Visible;
            CancelBtn.IsEnabled = true;
            PrimaryBtn.IsEnabled = true;
            PrimaryBtn.Content = "Tentar novamente";
            _state = SetupState.UninstallConfirm;
        }
    }

    internal void PreparePreviewState(string stateName)
    {
        _isAmdCpu = true;
        UpdateModeContext();
        UpdatePrerequisiteBanner();
        ProgressChecklistCard.Visibility = Visibility.Visible;

        switch (stateName)
        {
            case "Welcome":
                SetState(SetupState.Welcome, animate: false);
                break;

            case "Customize":
                SetState(SetupState.Customize, animate: false);
                break;

            case "Terms":
                SetState(SetupState.Terms, animate: false);
                break;

            case "AntiCheatQuestion":
                SetState(SetupState.AntiCheatQuestion, animate: false);
                break;

            case "Installing":
                InstallProgressBar.Value = 62;
                ProgressPercentText.Text = "62%";
                ProgressTitleText.Text = "Instalando o VivoWave...";
                ProgressStepText.Text = "Extraindo VivoWave.dll (62%)...";
                SetProgressChecklistStep(2);
                SetState(SetupState.Installing, animate: false);
                break;

            case "Done":
                _installedExePath = InstallDirBox.Text;
                DoneTitleText.Text = $"VivoWave {AppVersion} instalado com sucesso!";
                DoneDescText.Text = $"Pasta de instalação:\n{InstallDirBox.Text}\n\nDriver PawnIO instalado e pronto para leitura avançada de energia/temperatura.";
                DoneLaunchCheck.Visibility = Visibility.Visible;
                DoneLaunchCheck.IsChecked = true;
                SetState(SetupState.Done, animate: false);
                break;

            case "UninstallConfirm":
                ModeBadgeText.Text = "Desinstalação";
                ModeBadgeBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(40, 239, 68, 68));
                ModeBadgeBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, 248, 113, 113));
                ModeBadgeText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(254, 202, 202));
                SetState(SetupState.UninstallConfirm, animate: false);
                break;

            case "UnsupportedDevice":
                ModeBadgeText.Text = "Não compatível";
                ModeBadgeBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(40, 245, 158, 11));
                ModeBadgeBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(115, 251, 191, 36));
                ModeBadgeText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(254, 243, 199));
                PopulateUnsupportedDeviceDetails(new DetectedDeviceInfo
                {
                    SystemManufacturer = "Dell Inc.",
                    SystemProductName = "Inspiron 15 3520",
                    BaseBoardManufacturer = "Dell Inc.",
                    BaseBoardProduct = "0K9X3C",
                    CpuName = "Intel Core i5-1235U",
                    IsAsusDevice = false
                });
                SetState(SetupState.UnsupportedDevice, animate: false);
                break;
        }
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(left)),
            System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);

    private static string GetPayloadPath(string installDir, string entryName)
    {
        string path = System.IO.Path.GetFullPath(System.IO.Path.Combine(installDir, entryName));
        if (!path.StartsWith(installDir + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Há um caminho inválido no pacote do VivoWave.");
        EnsureRegularPath(path);
        return path;
    }

    private static void EnsureRegularPath(string path)
    {
        for (string? current = path; current is not null; current = System.IO.Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"A pasta de destino contém um redirecionamento: {current}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static void WaitForRunningAppToExit()
    {
        foreach (var (mutexName, eventName) in new[]
        {
            (@"Local\VivoWave_SingleInstance", @"Local\VivoWave_ExitApp"),
            (@"Local\VivoWave_SingleInstance_M1502YA", @"Local\VivoWave_ExitApp")
        })
        {
            if (!Mutex.TryOpenExisting(mutexName, out var mutex)) continue;
            using (mutex)
            {
                if (EventWaitHandle.TryOpenExisting(eventName, out var exitEvent))
                {
                    using (exitEvent) exitEvent.Set();
                }
                try
                {
                    if (!mutex.WaitOne(TimeSpan.FromSeconds(10)))
                        throw new IOException("Feche o VivoWave pela bandeja e tente novamente.");
                }
                catch (AbandonedMutexException) { }
                try { mutex.ReleaseMutex(); } catch { }
            }
        }

        // Aguarda processos VivoWave descarregarem DLLs (como Accessibility.dll) antes da extração
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            var running = Process.GetProcessesByName("VivoWave")
                .Where(p => p.Id != Environment.ProcessId)
                .ToArray();
            if (running.Length == 0)
                break;

            foreach (var p in running)
            {
                try
                {
                    if (!p.WaitForExit(1200) && EventWaitHandle.TryOpenExisting(@"Local\VivoWave_ExitApp", out var ev))
                    {
                        using (ev) ev.Set();
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }

        foreach (var leftover in Process.GetProcessesByName("VivoWave"))
        {
            try
            {
                if (leftover.Id != Environment.ProcessId && !leftover.HasExited)
                {
                    leftover.Kill(entireProcessTree: true);
                    leftover.WaitForExit(3000);
                }
            }
            catch { }
            finally { leftover.Dispose(); }
        }

        Thread.Sleep(250);
    }

    private static void RemoveUninstallerAfterExit(string path)
    {
        string directory = Path.GetDirectoryName(path)
            ?? throw new IOException("Pasta do desinstalador inválida.");
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = "/d /c \"choice /t 2 /d y /n >nul & del /f /q \"%VIVOWAVE_SETUP_EXE%\" >nul 2>&1 & rmdir /s /q \"%VIVOWAVE_SETUP_DIR%\" >nul 2>&1\"",
            CreateNoWindow = true,
            UseShellExecute = false
        };
        startInfo.Environment["VIVOWAVE_SETUP_EXE"] = path;
        startInfo.Environment["VIVOWAVE_SETUP_DIR"] = directory;
        using var cleanup = Process.Start(startInfo) ?? throw new IOException("Não foi possível programar a remoção do desinstalador.");
    }
}
