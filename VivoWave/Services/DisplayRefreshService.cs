using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VivoWave.Services;

public sealed record DisplayRefreshInfo(int Width, int Height, int CurrentHz, List<int> SupportedRates);

public sealed class DisplayRefreshService : IDisposable
{
    private const int ENUM_CURRENT_SETTINGS = -1;
    private const int DM_DISPLAYFREQUENCY = 0x00400000;
    private const int CDS_UPDATEREGISTRY = 0x00000001;
    private const int DISP_CHANGE_SUCCESSFUL = 0;

    private readonly ConfigService _config;
    private readonly object _sync = new();
    private bool _started;
    private bool _disposed;

    public string StatusSummary { get; private set; } = "Taxa de atualização padrão do Windows.";
    public event Action<string>? StatusChanged;

    public DisplayRefreshService(ConfigService config)
    {
        _config = config;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string? lpszDeviceName, ref DEVMODEW lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    public static DisplayRefreshInfo GetCurrentDisplayInfo()
    {
        var current = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        if (!EnumDisplaySettingsW(null, ENUM_CURRENT_SETTINGS, ref current))
            return new DisplayRefreshInfo(0, 0, 60, new List<int> { 60 });

        var rates = new HashSet<int>();
        if (current.dmDisplayFrequency > 0)
            rates.Add((int)current.dmDisplayFrequency);

        var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        for (int i = 0; EnumDisplaySettingsW(null, i, ref mode); i++)
        {
            if (mode.dmPelsWidth == current.dmPelsWidth &&
                mode.dmPelsHeight == current.dmPelsHeight &&
                mode.dmBitsPerPel == current.dmBitsPerPel &&
                mode.dmDisplayFrequency >= 30 &&
                mode.dmDisplayFrequency <= 480)
            {
                rates.Add((int)mode.dmDisplayFrequency);
            }
            mode.dmSize = (ushort)Marshal.SizeOf<DEVMODEW>();
        }

        var sorted = rates.OrderBy(r => r).ToList();
        return new DisplayRefreshInfo((int)current.dmPelsWidth, (int)current.dmPelsHeight, (int)current.dmDisplayFrequency, sorted);
    }

    public (bool Success, string Message) ApplyRefreshRate(int targetHz)
    {
        var info = GetCurrentDisplayInfo();
        if (info.SupportedRates.Count == 0)
            return (false, "Não foi possível ler as taxas de atualização da tela.");

        if (!info.SupportedRates.Contains(targetHz))
        {
            targetHz = info.SupportedRates.OrderBy(r => Math.Abs(r - targetHz)).First();
        }

        if (info.CurrentHz == targetHz)
            return (true, $"Tela já está em {targetHz} Hz.");

        var devMode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        if (!EnumDisplaySettingsW(null, ENUM_CURRENT_SETTINGS, ref devMode))
            return (false, "Falha ao consultar modo atual da tela.");

        devMode.dmDisplayFrequency = (uint)targetHz;
        devMode.dmFields = DM_DISPLAYFREQUENCY;

        int res = ChangeDisplaySettingsExW(null, ref devMode, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
        if (res != DISP_CHANGE_SUCCESSFUL)
            return (false, $"O driver de vídeo não aceitou alterar a tela para {targetHz} Hz (código {res}).");

        return (true, $"Taxa de atualização alterada para {targetHz} Hz.");
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_started || _disposed) return;
            _started = true;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        EvaluateNow();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.StatusChange || e.Mode == PowerModes.Resume)
            EvaluateNow();
    }

    public void EvaluateNow()
    {
        string summary;
        lock (_sync)
        {
            if (_disposed) return;
            var info = GetCurrentDisplayInfo();
            var cfg = _config.Current;

            if (!cfg.AutoRefreshRateEnabled)
            {
                summary = info.SupportedRates.Count > 1
                    ? $"Manual ({info.CurrentHz} Hz atual; disponíveis: {string.Join(", ", info.SupportedRates)} Hz)."
                    : $"Painel atual operando em {info.CurrentHz} Hz.";
            }
            else if (info.SupportedRates.Count <= 1)
            {
                summary = $"Ativo, mas este painel expõe apenas {info.CurrentHz} Hz no momento.";
            }
            else
            {
                bool onAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                int desired = onAc
                    ? (cfg.AcRefreshRateHz > 0 ? cfg.AcRefreshRateHz : info.SupportedRates.Max())
                    : (cfg.DcRefreshRateHz > 0 ? cfg.DcRefreshRateHz : info.SupportedRates.Min());
                var apply = ApplyRefreshRate(desired);
                summary = $"{(onAc ? "Na tomada" : "Na bateria")}: {apply.Message}";
            }

            StatusSummary = summary;
        }

        StatusChanged?.Invoke(summary);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_started)
            {
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                _started = false;
            }
        }
    }
}
