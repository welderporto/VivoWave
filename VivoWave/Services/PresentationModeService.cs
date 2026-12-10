using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VivoWave.Services;

public sealed class PresentationModeService : IDisposable
{
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;
    private const uint ES_CONTINUOUS = 0x80000000;

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "smss", "wininit", "winlogon", "services", "lsass",
        "svchost", "audiodg", "sihost", "ctfmon", "fontdrvhost", "SearchHost",
        "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost",
        "SystemSettings", "Taskmgr", "VivoWave", "Idle", "System"
    };

    private readonly AtkAcpiService _acpi;
    private readonly WindowsPowerService _power;
    private readonly EcoQoSService _ecoQoS;
    private readonly ExternalMonitorService _externalMonitor;
    private readonly object _sync = new();

    private readonly List<Action> _ecoRestorers = new();
    private int? _previousFanMode;
    private Guid _previousOverlay;
    private bool _previousPowerOnline;
    private bool _hasSavedOverlay;

    public bool IsActive { get; private set; }
    public string StatusSummary { get; private set; } = "Inativo";
    public event Action<bool>? StateChanged;

    public PresentationModeService(
        AtkAcpiService acpi,
        WindowsPowerService power,
        EcoQoSService ecoQoS,
        ExternalMonitorService externalMonitor)
    {
        _acpi = acpi;
        _power = power;
        _ecoQoS = ecoQoS;
        _externalMonitor = externalMonitor;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public (bool Success, string Message) Toggle() => IsActive ? Disable() : Enable();

    public (bool Success, string Message) Enable()
    {
        lock (_sync)
        {
            if (IsActive)
                return (true, "Modo Economia Extrema / Apresentação já está ativo.");

            try
            {
                _previousFanMode = _acpi.GetFanMode();
                var pState = _power.ReadCurrentState();
                _previousPowerOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                _previousOverlay = _previousPowerOnline ? pState.AcOverlay : pState.DcOverlay;
                _hasSavedOverlay = true;

                if (AppState.Instance.IsExclusiveModeActive)
                    _acpi.SetFanMode(1); // Silencioso

                _power.ApplyOverlayForPowerSource(_previousPowerOnline, WindowsPowerService.OverlayEfficiency);

                int ecoCount = ApplyBatchEcoQoS();
                SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);

                IsActive = true;
                StatusSummary = ecoCount > 0
                    ? $"Ativo (tela sempre acesa, perfil silencioso e economia em {ecoCount} apps em 2º plano)"
                    : "Ativo (tela sempre acesa e perfil de economia aplicado)";
            }
            catch (Exception ex)
            {
                return (false, $"Falha ao ativar Modo Apresentação ({ex.Message}).");
            }
        }

        StateChanged?.Invoke(true);
        return (true, StatusSummary);
    }

    public (bool Success, string Message) Disable()
    {
        lock (_sync)
        {
            if (!IsActive)
                return (true, "Modo Economia Extrema / Apresentação já está desativado.");

            RestoreInternal();
            IsActive = false;
            StatusSummary = "Inativo (configurações originais restauradas)";
        }

        _externalMonitor.EvaluateNow();
        StateChanged?.Invoke(false);
        return (true, StatusSummary);
    }

    private int ApplyBatchEcoQoS()
    {
        int currentPid = Environment.ProcessId;
        uint foregroundPid = 0;
        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero)
            GetWindowThreadProcessId(fg, out foregroundPid);

        int applied = 0;
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id <= 4 || proc.Id == currentPid || proc.Id == (int)foregroundPid)
                    continue;
                if (ProtectedProcessNames.Contains(proc.ProcessName))
                    continue;
                if (proc.MainWindowHandle != IntPtr.Zero)
                    continue; // preserva apps abertos visíveis

                var restorer = _ecoQoS.ApplyTemporarily(proc.Id);
                if (restorer is not null)
                {
                    _ecoRestorers.Add(restorer);
                    applied++;
                    if (applied >= 40) break;
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }
        return applied;
    }

    private void RestoreInternal()
    {
        try
        {
            SetThreadExecutionState(ES_CONTINUOUS);
        }
        catch { }

        foreach (var restore in _ecoRestorers)
        {
            try { restore(); } catch { }
        }
        _ecoRestorers.Clear();

        if (_hasSavedOverlay)
        {
            try { _power.ApplyOverlayForPowerSource(_previousPowerOnline, _previousOverlay); } catch { }
            _hasSavedOverlay = false;
        }

        if (_previousFanMode is int fanMode && AppState.Instance.IsExclusiveModeActive)
        {
            try { _acpi.SetFanMode(fanMode); } catch { }
            _previousFanMode = null;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (!IsActive) return;
            RestoreInternal();
            IsActive = false;
        }
    }
}
