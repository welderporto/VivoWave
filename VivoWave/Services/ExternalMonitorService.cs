using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VivoWave.Services;

public sealed record ExternalDisplayInfo(bool HasExternalMonitor, int ActiveDisplayCount, string OutputSummary);

/// <summary>
/// Detects external monitors and keeps AC clamshell mode active so ASUS Vivobook laptops
/// do not enter Modern Standby / unattended sleep when the lid is closed on an external display.
/// </summary>
public sealed class ExternalMonitorService : IDisposable
{
    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_CONTINUOUS = 0x80000000;
    private const int WM_POWERBROADCAST = 0x0218;
    private const int PBT_POWERSETTINGCHANGE = 0x8013;
    private static readonly Guid GuidLidSwitchStateChange = new("BA3E0F4D-B817-4094-A2D1-D56379E6A0F3");

    // Internal laptop panel connector technologies in Windows DisplayConfig:
    // 0x80000000 = OTHER, 6 = INTERNAL, 11 = DISPLAYPORT_EMBEDDED (eDP), 13 = UDI_EMBEDDED
    private const uint TECH_OTHER = 0x80000000;
    private const uint TECH_INTERNAL = 6;
    private const uint TECH_DP_EMBEDDED = 11;
    private const uint TECH_UDI_EMBEDDED = 13;

    private readonly ConfigService _config;
    private readonly WindowsPowerService _power;
    private readonly object _sync = new();

    private bool _started;
    private bool _disposed;
    private int? _savedAcLidAction;
    private int? _savedAcUnattendedSleep;
    private LidNotificationWindow? _lidWindow;

    public bool IsProtectionActive { get; private set; }
    public bool ExternalMonitorDetected { get; private set; }
    public bool IsLidClosed { get; private set; }
    public string StatusSummary { get; private set; } = "Aguardando verificação de monitores.";

    public event Action<string>? StatusChanged;
    public event Action<bool>? LidStateChanged;

    public ExternalMonitorService(ConfigService config, WindowsPowerService power)
    {
        _config = config;
        _power = power;
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_started || _disposed) return;
            _started = true;
            SystemEvents.DisplaySettingsChanged += OnDisplayOrPowerChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        EvaluateNow();
    }

    public void StartLidMonitoring()
    {
        lock (_sync)
        {
            if (_disposed || _lidWindow is not null) return;
            _lidWindow = new LidNotificationWindow(UpdateLidState);
        }
    }

    private void OnDisplayOrPowerChanged(object? sender, EventArgs e)
    {
        EvaluateNow();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.StatusChange || e.Mode == PowerModes.Resume)
            EvaluateNow();
    }

    public void UpdateLidState(bool isClosed)
    {
        bool changed;
        lock (_sync)
        {
            if (_disposed || IsLidClosed == isClosed) return;
            IsLidClosed = isClosed;
            changed = true;
        }
        if (changed)
            LidStateChanged?.Invoke(isClosed);
    }

    public void EvaluateNow()
    {
        string summary;
        lock (_sync)
        {
            if (_disposed) return;

            var info = DetectExternalMonitor();
            ExternalMonitorDetected = info.HasExternalMonitor;

            bool enabled = _config.Current.ExternalMonitorClamshellEnabled;
            bool onAcPower = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            bool shouldProtect = enabled && info.HasExternalMonitor && onAcPower;

            if (shouldProtect)
            {
                if (!IsProtectionActive)
                {
                    _savedAcLidAction ??= _power.ReadAcLidCloseAction();
                    _savedAcUnattendedSleep ??= _power.ReadAcUnattendedSleepSeconds();

                    var applyResult = _power.ApplyAcClamshellSettings(lidAction: 0, unattendedSleepSeconds: 0);
                    SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED);
                    IsProtectionActive = true;

                    summary = applyResult.Success
                        ? $"Ativo ({info.OutputSummary} em AC): tampa fechada sem suspender."
                        : $"Ativo via Windows API ({info.OutputSummary} em AC): execução contínua mantida ({applyResult.Message}).";
                }
                else
                {
                    SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED);
                    summary = $"Ativo ({info.OutputSummary} em AC): tampa fechada sem suspender.";
                }
            }
            else
            {
                RestoreIfProtected();

                if (!enabled)
                {
                    summary = info.HasExternalMonitor
                        ? $"Monitor externo detectado ({info.OutputSummary}), mas a proteção está desativada nas configurações."
                        : "Desativado nas configurações.";
                }
                else if (!info.HasExternalMonitor)
                {
                    summary = $"Nenhum monitor externo ativo ({info.ActiveDisplayCount} tela interna). Comportamento padrão da tampa mantido.";
                }
                else
                {
                    summary = $"Monitor externo detectado ({info.OutputSummary}), aguardando carregador na tomada (AC) para evitar descarga na bateria.";
                }
            }

            StatusSummary = summary;
        }

        StatusChanged?.Invoke(summary);
    }

    private void RestoreIfProtected()
    {
        if (!IsProtectionActive) return;

        try
        {
            SetThreadExecutionState(ES_CONTINUOUS);
            int lid = _savedAcLidAction ?? 1;
            int unattended = _savedAcUnattendedSleep ?? 120;
            _power.ApplyAcClamshellSettings(lid, unattended);
        }
        catch
        {
        }
        finally
        {
            _savedAcLidAction = null;
            _savedAcUnattendedSleep = null;
            IsProtectionActive = false;
        }
    }

    public static ExternalDisplayInfo DetectExternalMonitor()
    {
        try
        {
            int status = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount);
            if (status == 0 && pathCount > 0)
            {
                var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
                var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
                status = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
                if (status == 0 && pathCount > 0)
                {
                    var externalLabels = new List<string>();
                    for (int i = 0; i < pathCount; i++)
                    {
                        uint tech = paths[i].targetInfo.outputTechnology;
                        bool isInternal = tech == TECH_INTERNAL || tech == TECH_DP_EMBEDDED || tech == TECH_UDI_EMBEDDED || tech == TECH_OTHER;
                        if (!isInternal)
                            externalLabels.Add(DescribeTechnology(tech));
                    }

                    if (externalLabels.Count > 0)
                    {
                        return new ExternalDisplayInfo(
                            HasExternalMonitor: true,
                            ActiveDisplayCount: (int)pathCount,
                            OutputSummary: string.Join(" + ", externalLabels));
                    }

                    return new ExternalDisplayInfo(false, (int)pathCount, "Tela interna");
                }
            }
        }
        catch
        {
        }

        int screenCount = Screen.AllScreens.Length;
        bool hasExtraScreen = screenCount > 1;
        return new ExternalDisplayInfo(
            hasExtraScreen,
            screenCount,
            hasExtraScreen ? $"{screenCount} telas ativas" : "Tela única");
    }

    private static string DescribeTechnology(uint tech) => tech switch
    {
        5 => "HDMI",
        10 => "DisplayPort/USB-C",
        4 => "DVI",
        0 => "VGA",
        15 => "Monitor Virtual/Sem Fio",
        _ => $"Saída Externa ({tech})"
    };

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_started)
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplayOrPowerChanged;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                _started = false;
            }
            _lidWindow?.Dispose();
            _lidWindow = null;
            RestoreIfProtected();
        }
    }

    private sealed class LidNotificationWindow : NativeWindow, IDisposable
    {
        private readonly Action<bool> _onLidChanged;
        private IntPtr _notifyHandle;
        private bool _disposed;

        public LidNotificationWindow(Action<bool> onLidChanged)
        {
            _onLidChanged = onLidChanged;
            CreateHandle(new CreateParams { Caption = "VivoWaveLidMonitor" });
            Guid lidGuid = GuidLidSwitchStateChange;
            _notifyHandle = RegisterPowerSettingNotification(Handle, ref lidGuid, 0);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_POWERBROADCAST && m.WParam.ToInt32() == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
            {
                Guid settingGuid = Marshal.PtrToStructure<Guid>(m.LParam);
                if (settingGuid == GuidLidSwitchStateChange)
                {
                    int dataLength = Marshal.ReadInt32(m.LParam, 16);
                    if (dataLength >= 1)
                    {
                        int val = Marshal.ReadInt32(m.LParam, 20);
                        _onLidChanged(val == 0);
                    }
                }
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_notifyHandle != IntPtr.Zero)
            {
                try { UnregisterPowerSettingNotification(_notifyHandle); } catch { }
                _notifyHandle = IntPtr.Zero;
            }
            try
            {
                if (Handle != IntPtr.Zero)
                    DestroyHandle();
            }
            catch { }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid PowerSettingGuid, int Flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr Handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        IntPtr currentTopologyId);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        public ulong union0;
        public ulong union1;
        public ulong union2;
        public ulong union3;
        public ulong union4;
        public ulong union5;
    }
}
