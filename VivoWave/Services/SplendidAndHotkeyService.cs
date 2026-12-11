using System.Diagnostics;
using System.IO;
using System.Management;
using Microsoft.Win32;

namespace VivoWave.Services;

public sealed class SplendidAndHotkeyService : IDisposable
{
    private readonly ConfigService _config;
    private readonly AtkAcpiService _acpi;
    private readonly WindowsPowerService _power;
    private ManagementEventWatcher? _wmiWatcher;

    public event Action? RequestOpenWindow;
    public event Action<int>? FanModeCycled;
    public event Action<bool>? PowerSourceChanged;

    public SplendidAndHotkeyService(ConfigService config, AtkAcpiService acpi, WindowsPowerService power)
    {
        _config = config;
        _acpi = acpi;
        _power = power;
    }

    public void Start()
    {
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        if (AppState.Instance.IsExclusiveModeActive)
            TryStartWmiWatcher();
    }

    public void RefreshExclusiveWatcherState(bool active)
    {
        if (active)
        {
            if (_wmiWatcher is null)
                TryStartWmiWatcher();
        }
        else
        {
            StopWmiWatcher();
        }
    }

    private void StopWmiWatcher()
    {
        if (_wmiWatcher is null) return;
        try { _wmiWatcher.EventArrived -= OnAsusWmiEvent; } catch { }
        try { _wmiWatcher.Stop(); } catch { }
        try { _wmiWatcher.Dispose(); } catch { }
        _wmiWatcher = null;
    }

    private void TryStartWmiWatcher()
    {
        try
        {
            _wmiWatcher = new ManagementEventWatcher(@"root\wmi", "SELECT * FROM AsusAtkWmiEvent");
            _wmiWatcher.EventArrived += OnAsusWmiEvent;
            _wmiWatcher.Start();
        }
        catch { }
    }

    private void OnAsusWmiEvent(object sender, EventArrivedEventArgs e)
    {
        try
        {
            if (!AppState.Instance.IsExclusiveModeActive)
                return; // Modo Seguro / Complementar não intercepta hotkeys do MyASUS

            if (e.NewEvent["EventID"] is null) return;
            uint eventId = Convert.ToUInt32(e.NewEvent["EventID"]);

            switch (eventId)
            {
                case 134: // Fn+F12 (tecla MyASUS)
                    HandleFnF12();
                    break;
                case 174: // Fn+F / Fn+F5 (ciclar perfil)
                    int cur = _acpi.GetFanMode() ?? 0;
                    int next = (cur + 1) % 3; // 0 -> 1 -> 2 -> 0
                    if (_acpi.SetFanMode(next).Success)
                        FanModeCycled?.Invoke(next);
                    break;
                case 123: // AC/DC plug/unplug ACPI
                    HandleAcDcSwitch();
                    break;
            }
        }
        catch { }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.StatusChange)
        {
            HandleAcDcSwitch();
        }
    }

    private void HandleAcDcSwitch()
    {
        bool isAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        PowerSourceChanged?.Invoke(isAc);

        if (!_config.Current.AutoAcDcSwitchEnabled)
            return;

        var preset = isAc ? _config.Current.AcProfile : _config.Current.DcProfile;
        if (AppState.Instance.IsExclusiveModeActive)
        {
            _acpi.SetFanMode(preset.AcpiMode);
        }

        if (Guid.TryParse(preset.WindowsOverlayGuid, out var ov))
        {
            _power.ApplyOverlayForCurrentLine(ov);
        }

        _power.ApplyProcessorSettings(isAc, preset.PerfBoostMode, preset.ProcFreqMaxMhz, preset.ProcThrottleMinPct);
    }

    private void HandleFnF12()
    {
        switch (_config.Current.FnF12Action)
        {
            case "OpenApp":
                RequestOpenWindow?.Invoke();
                break;
            case "CycleProfile":
                int cur = _acpi.GetFanMode() ?? 0;
                int next = (cur + 1) % 3;
                if (_acpi.SetFanMode(next).Success)
                    FanModeCycled?.Invoke(next);
                break;
            case "Custom":
                if (!string.IsNullOrWhiteSpace(_config.Current.FnF12CustomCommand))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = _config.Current.FnF12CustomCommand,
                        UseShellExecute = true
                    });
                }
                break;
        }
    }

    public string? FindAsusSplendidExe()
    {
        try
        {
            using var reg = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ATKWMIACPIIO");
            string? rawPath = reg?.GetValue("ImagePath")?.ToString();
            if (!string.IsNullOrWhiteSpace(rawPath))
            {
                string expanded = rawPath.Replace(@"\??\", string.Empty, StringComparison.OrdinalIgnoreCase);
                if (expanded.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
                {
                    expanded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), expanded[@"\SystemRoot\".Length..]);
                }
                string? dir = Path.GetDirectoryName(expanded);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    string candidate = Path.Combine(dir, "AsusSplendid.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        catch { }

        var fallbackDirs = Directory.Exists(@"C:\Windows\System32\DriverStore\FileRepository")
            ? Directory.GetDirectories(@"C:\Windows\System32\DriverStore\FileRepository", "asussci2.inf_amd64_*")
            : Array.Empty<string>();
        foreach (var d in fallbackDirs)
        {
            var candidate = Path.Combine(d, "ASUSOptimization", "AsusSplendid.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public List<string> ListInstalledIcmProfiles()
    {
        var dir = @"C:\ProgramData\ASUS\ASUS System Control Interface\AsusOptimization\Splendid";
        if (!Directory.Exists(dir)) return new();
        return Directory.GetFiles(dir, "*.icm").Select(Path.GetFileName).Where(n => n is not null).Cast<string>().ToList();
    }

    public (bool Success, string Message) ApplySplendidMode(string mode)
    {
        var exe = FindAsusSplendidExe();
        if (exe is null)
            return (false, "AsusSplendid.exe não localizado no DriverStore.");

        string arg = mode switch
        {
            "Normal" => "VivoNormal",
            "Vívido" => "VivoVivid",
            "Eye Care" => "VivoEyecare",
            "Monocromático" => "VivoMonochrome",
            _ => "VivoNormal"
        };

        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arg,
                CreateNoWindow = true,
                UseShellExecute = false
            });
            p?.WaitForExit(3000);
            _config.Update(c => c.SplendidMode = mode);
            return (true, AppState.Instance.ShowTechnicalDetails
                ? $"Comando Splendid '{arg}' enviado para AsusSplendid.exe."
                : $"Modo de cor da tela alterado para {mode}.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao executar AsusSplendid.exe: {ex.Message}");
        }
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        StopWmiWatcher();
    }
}
