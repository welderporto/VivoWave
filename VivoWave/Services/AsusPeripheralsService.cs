using HidSharp;
using Microsoft.Win32;

namespace VivoWave.Services;

public enum PeripheralKind
{
    Mouse,
    Keyboard,
    Headset
}

public sealed class AsusPeripheralDevice
{
    public string Id { get; init; } = string.Empty;
    public PeripheralKind Kind { get; init; }
    public string Name { get; init; } = string.Empty;
    public int VendorId { get; init; }
    public int ProductId { get; init; }
    public string DevicePath { get; init; } = string.Empty;
    public byte ReportId { get; init; }
    public int PacketSize { get; init; } = 64;
    public bool IsOmni { get; init; }

    public bool IsReady { get; set; }
    public int BatteryPct { get; set; } = -1;
    public bool Charging { get; set; }

    // Mouse
    public int DpiStage { get; set; } = 1;
    public int CurrentDpi { get; set; } = 800;
    public int PollingRateIndex { get; set; } = 3; // 3 = 1000 Hz
    public int LiftOffDistance { get; set; } = 0; // 0=Baixo, 1=Alto
    public bool AngleSnapping { get; set; }

    // Iluminação comum
    public int LightingModeIndex { get; set; } = 1;
    public int BrightnessPct { get; set; } = 60;
    public byte ColorR { get; set; } = 14;
    public byte ColorG { get; set; } = 165;
    public byte ColorB { get; set; } = 233;

    // Headset
    public bool EqualizerEnabled { get; set; }
    public string EqualizerPresetName { get; set; } = "Default";
    public bool SidetoneEnabled { get; set; }
    public int SidetoneLevel { get; set; } = 10;
    public bool NoiseReductionEnabled { get; set; }
    public int NoiseReductionLevel { get; set; } = 1;
    public int AncMode { get; set; } = 0;
}

/// <summary>
/// Detecta e controla periféricos ASUS (mouses, teclados, headsets ROG/TUF e Aura RGB do notebook)
/// via HidSharp sobre USB HID (VID 0x0B05, Usage Page 0xFF00 e receptor ROG OMNI 0x1ACE).
/// </summary>
public sealed class AsusPeripheralsService : IDisposable
{
    public const int AsusVendorId = 0x0B05;
    public const int OmniReceiverPid = 0x1ACE;
    private const byte AuraReportId = 0x5D;

    private static readonly int[] LaptopAuraPids = { 0x1866, 0x19B6, 0x1854, 0x1869, 0x193B, 0x1A30, 0x18C6, 0x19E5 };

    private static readonly Dictionary<int, string> KnownMice = new()
    {
        [0x1A76] = "ROG Harpe Ace Aim Lab Edition",
        [0x1A78] = "ROG Harpe Ace Aim Lab (Wired)",
        [0x1AB1] = "ROG Harpe Ace Mini",
        [0x1AD0] = "ROG Harpe II Ace Wireless",
        [0x1B65] = "ROG Harpe Ace Mini (OMNI)",
        [0x1A94] = "ROG Harpe Ace Aim Lab (OMNI)",
        [0x1B68] = "ROG Harpe Ace Extreme (OMNI)",
        [0x197B] = "ROG Gladius III Wireless",
        [0x197D] = "ROG Gladius III Wired",
        [0x1A68] = "ROG Gladius III Aimpoint",
        [0x1A6A] = "ROG Gladius III Aimpoint (Wired)",
        [0x1A72] = "ROG Gladius III Aimpoint (OMNI)",
        [0x195E] = "ROG Keris Wireless",
        [0x1960] = "ROG Keris Wired",
        [0x1A62] = "ROG Keris Wireless Aimpoint",
        [0x1A64] = "ROG Keris Aimpoint (Wired)",
        [0x1B07] = "ROG Keris II Ace",
        [0x1B1A] = "ROG Keris II Ace (OMNI)",
        [0x1C0E] = "ROG Keris II Origin (OMNI)",
        [0x18E3] = "ROG Chakram Wireless",
        [0x18E5] = "ROG Chakram Wired",
        [0x1A18] = "ROG Chakram X Wireless",
        [0x1A1A] = "ROG Chakram X Wired",
        [0x1977] = "ROG Spatha X Wireless",
        [0x1979] = "ROG Spatha X Wired",
        [0x18E1] = "ROG Strix Impact II",
        [0x1947] = "ROG Strix Impact II Wireless",
        [0x1A92] = "ROG Strix Impact III",
        [0x1AD7] = "ROG Strix Impact III Wireless (OMNI)",
        [0x1910] = "ASUS TUF Gaming M3",
        [0x19F0] = "ASUS TUF Gaming M4 Wireless",
        [0x19F2] = "ASUS TUF Gaming M4 Air"
    };

    private static readonly Dictionary<int, string> KnownKeyboards = new()
    {
        [0x1A83] = "ROG Azoth (Wired)",
        [0x1A85] = "ROG Azoth Wireless",
        [0x1B31] = "ROG Azoth Extreme",
        [0x1B42] = "ROG Azoth Extreme (OMNI)",
        [0x1AB5] = "ROG Strix Scope II",
        [0x1AB7] = "ROG Strix Scope II RX",
        [0x1AB9] = "ROG Strix Scope II 96 Wireless",
        [0x1AB0] = "ROG Strix Scope II 96 (OMNI)",
        [0x1B7A] = "ROG Strix Scope II 96 RX (OMNI)",
        [0x193C] = "ROG Falchion",
        [0x193E] = "ROG Falchion Wireless",
        [0x1B01] = "ROG Falchion RX Low Profile",
        [0x1B06] = "ROG Falchion RX (OMNI)",
        [0x196B] = "ROG Claymore II",
        [0x196D] = "ROG Claymore II Wireless",
        [0x19E5] = "ROG Strix Flare II Animate"
    };

    private static readonly Dictionary<int, string> KnownHeadsets = new()
    {
        [0x1B3B] = "ROG Delta II",
        [0x1B3D] = "ROG Delta II KJP",
        [0x1940] = "ROG Delta S",
        [0x19F8] = "ROG Delta S Wireless",
        [0x1A0F] = "ROG Delta S Animate",
        [0x1B50] = "ROG Pelta",
        [0x1A12] = "ROG Fusion II 500",
        [0x1A14] = "ROG Fusion II 300",
        [0x1A26] = "ROG Cetra True Wireless SpeedNova",
        [0x1914] = "ROG Strix Go 2.4"
    };

    public static readonly (string Name, byte[] Gains)[] HeadsetEqPresets =
    {
        ("Default (Neutro)", new byte[] { 50, 50, 50, 50, 50, 50, 50, 50, 50, 50 }),
        ("Clássico", new byte[] { 50, 50, 100, 100, 50, 50, 50, 50, 66, 66 }),
        ("Hip Hop", new byte[] { 50, 50, 90, 58, 40, 40, 50, 50, 82, 82 }),
        ("Jazz", new byte[] { 50, 50, 50, 74, 74, 74, 50, 66, 82, 82 }),
        ("Metal", new byte[] { 50, 50, 50, 50, 50, 50, 74, 50, 74, 58 }),
        ("Rock", new byte[] { 50, 50, 66, 74, 40, 40, 50, 50, 82, 82 }),
        ("Techno", new byte[] { 50, 50, 82, 40, 40, 32, 50, 50, 90, 90 }),
        ("Vocal", new byte[] { 50, 50, 66, 58, 50, 50, 50, 50, 32, 8 }),
    };

    private readonly object _lock = new();
    private readonly List<AsusPeripheralDevice> _devices = new();
    private System.Timers.Timer? _debounceTimer;
    private bool _started;
    private bool _laptopAuraSupported;
    private string? _laptopAuraPath;

    public event Action? PeripheralsChanged;

    public bool SupportsLaptopAura => _laptopAuraSupported;

    public List<AsusPeripheralDevice> GetSnapshot()
    {
        lock (_lock)
        {
            return _devices.ToList();
        }
    }

    public int DeviceCount
    {
        get
        {
            lock (_lock) return _devices.Count;
        }
    }

    public void Start()
    {
        if (_started) return;
        _started = true;

        _debounceTimer = new System.Timers.Timer(1000) { AutoReset = false };
        _debounceTimer.Elapsed += (_, _) => ScanNow();

        try { DeviceList.Local.Changed += OnHidDeviceListChanged; } catch { }
        Task.Run(ScanNow);
    }

    private void OnHidDeviceListChanged(object? sender, DeviceListChangedEventArgs e)
    {
        _debounceTimer?.Stop();
        _debounceTimer?.Start();
    }

    public void ScanNow()
    {
        try
        {
            var hidDevices = DeviceList.Local.GetHidDevices(AsusVendorId).ToList();
            var detected = new List<AsusPeripheralDevice>();
            var addedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            DetectLaptopAura(hidDevices);
            DetectOmniReceiverDevices(hidDevices, detected, addedKeys);

            foreach (var dev in hidDevices)
            {
                if (dev.ProductID == OmniReceiverPid) continue;
                if (LaptopAuraPids.Contains(dev.ProductID)) continue;

                int maxOut;
                try { maxOut = dev.GetMaxOutputReportLength(); } catch { continue; }
                if (maxOut < 64) continue;

                if (!HasVendorUsagePage(dev, 0xFF00)) continue;

                string prodName = "";
                try { prodName = dev.GetProductName() ?? ""; } catch { }

                PeripheralKind? kind = ClassifyPeripheral(dev.ProductID, prodName);
                if (kind is null) continue;

                string key = $"{kind}:{dev.ProductID:X4}";
                if (!addedKeys.Add(key)) continue;

                string displayName = ResolveName(kind.Value, dev.ProductID, prodName);
                var p = new AsusPeripheralDevice
                {
                    Id = key,
                    Kind = kind.Value,
                    Name = displayName,
                    VendorId = dev.VendorID,
                    ProductId = dev.ProductID,
                    DevicePath = dev.DevicePath,
                    ReportId = kind == PeripheralKind.Headset ? (byte)0xCC : (byte)0x00,
                    PacketSize = kind == PeripheralKind.Keyboard ? 65 : 64,
                    IsOmni = false
                };

                ReadInitialState(p);
                detected.Add(p);
            }

            lock (_lock)
            {
                _devices.Clear();
                _devices.AddRange(detected);
            }

            PeripheralsChanged?.Invoke();
        }
        catch { }
    }

    private void DetectLaptopAura(List<HidDevice> hidDevices)
    {
        foreach (var dev in hidDevices)
        {
            if (!LaptopAuraPids.Contains(dev.ProductID)) continue;
            try
            {
                if (dev.GetMaxFeatureReportLength() >= 17)
                {
                    _laptopAuraPath = dev.DevicePath;
                    _laptopAuraSupported = true;
                    return;
                }
            }
            catch { }
        }
        _laptopAuraSupported = false;
        _laptopAuraPath = null;
    }

    private void DetectOmniReceiverDevices(List<HidDevice> hidDevices, List<AsusPeripheralDevice> detected, HashSet<string> addedKeys)
    {
        var omnis = hidDevices.Where(x => x.ProductID == OmniReceiverPid && x.DevicePath.Contains("mi_02&col01", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var omni in omnis)
        {
            try
            {
                string instance = OmniInstance(omni.DevicePath);
                var cfg = new OpenConfiguration();
                cfg.SetOption(OpenOption.Interruptible, true);
                cfg.SetOption(OpenOption.Exclusive, false);

                byte[] pairedResp = new byte[64];
                using (var s = omni.Open(cfg))
                {
                    s.ReadTimeout = 500;
                    s.WriteTimeout = 500;
                    s.Write(new byte[] { 0x01, 0xA0, 0x00, 0x00 });
                    s.Read(pairedResp);
                }

                for (int offset = 5; offset + 3 < pairedResp.Length; offset += 4)
                {
                    int pairedPid = pairedResp[offset] | (pairedResp[offset + 1] << 8);
                    if (pairedPid == 0) break;

                    if (KnownMice.TryGetValue(pairedPid, out string? mouseName))
                    {
                        var col03 = hidDevices.FirstOrDefault(x => x.ProductID == OmniReceiverPid
                            && x.DevicePath.Contains("mi_02&col03", StringComparison.OrdinalIgnoreCase)
                            && OmniInstance(x.DevicePath) == instance);
                        if (col03 is not null && addedKeys.Add($"Mouse:OMNI:{pairedPid:X4}"))
                        {
                            var pm = new AsusPeripheralDevice
                            {
                                Id = $"Mouse:OMNI:{pairedPid:X4}",
                                Kind = PeripheralKind.Mouse,
                                Name = mouseName,
                                VendorId = AsusVendorId,
                                ProductId = OmniReceiverPid,
                                DevicePath = col03.DevicePath,
                                ReportId = 0x03,
                                PacketSize = 64,
                                IsOmni = true
                            };
                            ReadInitialState(pm);
                            detected.Add(pm);
                        }
                    }
                    else if (KnownKeyboards.TryGetValue(pairedPid, out string? kbName))
                    {
                        var col02 = hidDevices.FirstOrDefault(x => x.ProductID == OmniReceiverPid
                            && x.DevicePath.Contains("mi_02&col02", StringComparison.OrdinalIgnoreCase)
                            && OmniInstance(x.DevicePath) == instance);
                        if (col02 is not null && addedKeys.Add($"Keyboard:OMNI:{pairedPid:X4}"))
                        {
                            var pkb = new AsusPeripheralDevice
                            {
                                Id = $"Keyboard:OMNI:{pairedPid:X4}",
                                Kind = PeripheralKind.Keyboard,
                                Name = kbName,
                                VendorId = AsusVendorId,
                                ProductId = OmniReceiverPid,
                                DevicePath = col02.DevicePath,
                                ReportId = 0x02,
                                PacketSize = 65,
                                IsOmni = true
                            };
                            ReadInitialState(pkb);
                            detected.Add(pkb);
                        }
                    }
                }
            }
            catch { }
        }
    }

    private static string OmniInstance(string devicePath)
    {
        var parts = devicePath.Split('#');
        if (parts.Length < 3) return devicePath;
        int cut = parts[2].LastIndexOf('&');
        return cut > 0 ? parts[2][..cut] : parts[2];
    }

    private static bool HasVendorUsagePage(HidDevice dev, int usagePage)
    {
        try
        {
            return dev.GetReportDescriptor().DeviceItems
                .Any(i => i.Usages.GetAllValues().Any(u => (u >> 16) == usagePage));
        }
        catch
        {
            return false;
        }
    }

    private static PeripheralKind? ClassifyPeripheral(int pid, string prodName)
    {
        if (KnownMice.ContainsKey(pid)) return PeripheralKind.Mouse;
        if (KnownKeyboards.ContainsKey(pid)) return PeripheralKind.Keyboard;
        if (KnownHeadsets.ContainsKey(pid)) return PeripheralKind.Headset;

        if (prodName.Contains("Mouse", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Harpe", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Gladius", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Keris", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Chakram", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Impact", StringComparison.OrdinalIgnoreCase))
            return PeripheralKind.Mouse;

        if (prodName.Contains("Keyboard", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Azoth", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Falchion", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Scope", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Flare", StringComparison.OrdinalIgnoreCase))
            return PeripheralKind.Keyboard;

        if (prodName.Contains("Headset", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Delta", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Pelta", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Cetra", StringComparison.OrdinalIgnoreCase) ||
            prodName.Contains("Fusion", StringComparison.OrdinalIgnoreCase))
            return PeripheralKind.Headset;

        return null;
    }

    private static string ResolveName(PeripheralKind kind, int pid, string prodName)
    {
        if (kind == PeripheralKind.Mouse && KnownMice.TryGetValue(pid, out var mn)) return mn;
        if (kind == PeripheralKind.Keyboard && KnownKeyboards.TryGetValue(pid, out var kn)) return kn;
        if (kind == PeripheralKind.Headset && KnownHeadsets.TryGetValue(pid, out var hn)) return hn;
        return string.IsNullOrWhiteSpace(prodName) ? $"Periférico ASUS ({kind} 0x{pid:X4})" : prodName.Trim();
    }

    private static void ReadInitialState(AsusPeripheralDevice p)
    {
        try
        {
            switch (p.Kind)
            {
                case PeripheralKind.Mouse:
                {
                    var bat = ExchangeHid(p, new byte[] { p.ReportId, 0x12, 0x07 });
                    if (bat is not null && bat[1] == 0x12 && bat[2] == 0x07)
                    {
                        p.BatteryPct = bat[5] is >= 0 and <= 100 ? bat[5] : -1;
                        p.Charging = bat[10] > 0;
                    }
                    var perf = ExchangeHid(p, new byte[] { p.ReportId, 0x12, 0x04, 0x00 });
                    if (perf is not null && perf[1] == 0x12 && perf[2] == 0x04)
                    {
                        p.PollingRateIndex = Math.Clamp(perf[13] & 0x07, 0, 6);
                        p.AngleSnapping = perf[17] == 0x01;
                        int encodedDpi = perf[5] | (perf[6] << 8);
                        int dpi = Math.Clamp((encodedDpi + 1) * 50, 100, 32000);
                        p.CurrentDpi = dpi;
                    }
                    p.IsReady = bat is not null || perf is not null;
                    break;
                }
                case PeripheralKind.Keyboard:
                {
                    var bat = ExchangeHid(p, new byte[] { p.ReportId, 0x12, 0x01 });
                    if (bat is not null && bat[1] == 0x12 && bat[2] == 0x01)
                    {
                        p.BatteryPct = bat[6] is >= 0 and <= 100 ? bat[6] : -1;
                        p.Charging = bat[9] == 1;
                    }
                    p.IsReady = true;
                    break;
                }
                case PeripheralKind.Headset:
                {
                    var bat = ExchangeHid(p, new byte[] { p.ReportId, 0x12, 0x07 });
                    if (bat is not null && bat[6] <= 100)
                    {
                        p.BatteryPct = bat[6];
                        var ch = ExchangeHid(p, new byte[] { p.ReportId, 0x12, 0x08 });
                        p.Charging = ch is not null && ch[5] == 1;
                    }
                    var eq = ExchangeHid(p, new byte[] { p.ReportId, 0x12, 0x21 });
                    if (eq is not null) p.EqualizerEnabled = eq[5] == 1;
                    var stEn = ExchangeHid(p, new byte[] { p.ReportId, 0x12, 0x24 });
                    if (stEn is not null) p.SidetoneEnabled = stEn[5] == 1;
                    var stLvl = ExchangeHid(p, new byte[] { p.ReportId, 0x12, 0x19 });
                    if (stLvl is not null) p.SidetoneLevel = Math.Clamp((int)stLvl[5], 0, 20);
                    var nr = ExchangeHid(p, new byte[] { p.ReportId, 0x41, 0x20 });
                    if (nr is not null)
                    {
                        p.NoiseReductionEnabled = nr[5] == 1;
                        p.NoiseReductionLevel = Math.Clamp((int)nr[6], 0, 2);
                    }
                    p.IsReady = true;
                    break;
                }
            }
        }
        catch { }
    }

    public (bool Success, string Message) ApplyMouseSettings(
        AsusPeripheralDevice mouse, int dpi, int dpiStage, int pollingIdx, int liftOff, bool angleSnapping,
        int lightMode, int brightnessPct, byte r, byte g, byte b)
    {
        try
        {
            int clampedDpi = Math.Clamp(dpi, 100, 32000);
            int stage = Math.Clamp(dpiStage, 1, 4);
            ushort enc = (ushort)Math.Max(0, (clampedDpi - 50) / 50);

            ExchangeHid(mouse, new byte[] { mouse.ReportId, 0x51, 0x31, 0x09, 0x00, (byte)stage });
            ExchangeHid(mouse, new byte[] { mouse.ReportId, 0x51, 0x31, (byte)(stage - 1), 0x00, (byte)(enc & 0xFF), (byte)((enc >> 8) & 0xFF) });
            ExchangeHid(mouse, new byte[] { mouse.ReportId, 0x51, 0x31, 0x04, 0x00, (byte)Math.Clamp(pollingIdx, 0, 6) });
            ExchangeHid(mouse, new byte[] { mouse.ReportId, 0x51, 0x35, 0x00, 0x00, (byte)Math.Clamp(liftOff, 0, 1) });
            ExchangeHid(mouse, new byte[] { mouse.ReportId, 0x51, 0x31, 0x06, 0x00, (byte)(angleSnapping ? 1 : 0) });

            // Iluminação
            if (lightMode == 0xF0)
            {
                ExchangeHid(mouse, new byte[] { mouse.ReportId, 0x51, 0x28, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
            }
            else
            {
                int br = Math.Clamp(brightnessPct / 25, 0, 4);
                ExchangeHid(mouse, new byte[] { mouse.ReportId, 0x51, 0x28, 0x03, 0x00, (byte)lightMode, (byte)br, r, g, b });
            }

            // Flush/Save na memória do mouse
            ExchangeHid(mouse, new byte[] { mouse.ReportId, 0x50, 0x03 });

            mouse.DpiStage = stage;
            mouse.CurrentDpi = clampedDpi;
            mouse.PollingRateIndex = pollingIdx;
            mouse.LiftOffDistance = liftOff;
            mouse.AngleSnapping = angleSnapping;
            mouse.LightingModeIndex = lightMode;
            mouse.BrightnessPct = brightnessPct;
            mouse.ColorR = r; mouse.ColorG = g; mouse.ColorB = b;

            return (true, $"Configurações aplicadas ao mouse {mouse.Name} ({clampedDpi} DPI).");
        }
        catch (Exception ex)
        {
            return (false, $"Falha ao gravar ajustes em {mouse.Name}: {ex.Message}");
        }
    }

    public (bool Success, string Message) ApplyKeyboardLighting(
        AsusPeripheralDevice kb, int mode, int brightnessPct, int speedIdx, byte r, byte g, byte b)
    {
        try
        {
            byte speedByte = speedIdx switch { 0 => 255, 2 => 10, _ => 30 };
            byte[] pkt = new byte[19];
            pkt[0] = kb.ReportId;
            pkt[1] = 0x51;
            pkt[2] = 0x2C;
            pkt[3] = (byte)Math.Clamp(mode, 0, 9);
            pkt[5] = speedByte;
            pkt[6] = (byte)Math.Clamp(brightnessPct, 0, 100);
            pkt[7] = (r == 0 && g == 0 && b == 0) ? (byte)1 : (byte)0;
            pkt[9] = 0x02;
            pkt[10] = r;
            pkt[11] = g;
            pkt[12] = b;

            var resp = ExchangeHid(kb, pkt);
            if (resp is null)
                return (false, $"{kb.Name} não respondeu ao comando HID Aura.");

            ExchangeHid(kb, new byte[] { kb.ReportId, 0x50, 0x03 });
            kb.LightingModeIndex = mode;
            kb.BrightnessPct = brightnessPct;
            kb.ColorR = r; kb.ColorG = g; kb.ColorB = b;
            return (true, $"Iluminação Aura aplicada em {kb.Name}.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao configurar {kb.Name}: {ex.Message}");
        }
    }

    public (bool Success, string Message) ApplyHeadsetSettings(
        AsusPeripheralDevice hs,
        int lightMode, int brightnessPct, byte r, byte g, byte b,
        bool eqEnabled, string eqPresetName,
        bool sidetoneEnabled, int sidetoneLevel,
        bool noiseRedEnabled, int noiseRedLevel,
        int ancMode)
    {
        try
        {
            if (lightMode == 0)
            {
                ExchangeHid(hs, new byte[] { hs.ReportId, 0x51, 0x10, 0x00, 0x00, 0x00 });
            }
            else
            {
                ExchangeHid(hs, new byte[] { hs.ReportId, 0x51, 0x10, 0x00, 0x00, 0x01 });
                ExchangeHid(hs, new byte[] { hs.ReportId, 0x51, 0x28, 0x00, 0x00, (byte)Math.Clamp(lightMode, 1, 5), (byte)Math.Clamp(brightnessPct, 0, 100), r, g, b });
            }

            if (eqEnabled)
            {
                var preset = HeadsetEqPresets.FirstOrDefault(p => p.Name == eqPresetName);
                byte[] gains = preset.Gains ?? HeadsetEqPresets[0].Gains;
                ExchangeHid(hs, new byte[] { hs.ReportId, 0x41, 0x03, 0x00, 0x00, 0x01 });
                Thread.Sleep(60);
                ExchangeHid(hs, new byte[] { hs.ReportId, 0x41, 0x04, 0x00, 0x00 }.Concat(gains).ToArray());
                for (byte band = 0; band < gains.Length; band++)
                    ExchangeHid(hs, new byte[] { hs.ReportId, 0x41, 0x06, 0x00, 0x00, band, gains[band] });
            }
            else
            {
                ExchangeHid(hs, new byte[] { hs.ReportId, 0x41, 0x03, 0x00, 0x00, 0x00 });
            }

            ExchangeHid(hs, new byte[] { hs.ReportId, 0x41, 0x11, 0x00, 0x00, (byte)(sidetoneEnabled ? 1 : 0) });
            ExchangeHid(hs, new byte[] { hs.ReportId, 0x61, 0x11, 0x00, 0x00, (byte)Math.Clamp(sidetoneLevel, 0, 20) });

            ExchangeHid(hs, new byte[] { hs.ReportId, 0x41, 0x02, 0x00, 0x00, (byte)(noiseRedEnabled ? 1 : 0) });
            ExchangeHid(hs, new byte[] { hs.ReportId, 0x41, 0x10, 0x00, 0x00, (byte)Math.Clamp(noiseRedLevel, 0, 2) });

            ExchangeHid(hs, new byte[] { hs.ReportId, 0x41, 0x08, 0x00, 0x00, (byte)Math.Clamp(ancMode, 0, 2) });

            hs.LightingModeIndex = lightMode;
            hs.BrightnessPct = brightnessPct;
            hs.ColorR = r; hs.ColorG = g; hs.ColorB = b;
            hs.EqualizerEnabled = eqEnabled;
            hs.EqualizerPresetName = eqPresetName;
            hs.SidetoneEnabled = sidetoneEnabled;
            hs.SidetoneLevel = sidetoneLevel;
            hs.NoiseReductionEnabled = noiseRedEnabled;
            hs.NoiseReductionLevel = noiseRedLevel;
            hs.AncMode = ancMode;

            return (true, $"Configurações de áudio e iluminação aplicadas ao headset {hs.Name}.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao configurar {hs.Name}: {ex.Message}");
        }
    }

    public (bool Success, string Message) ApplyLaptopAura(int mode, int speedIdx, byte r, byte g, byte b)
    {
        if (!_laptopAuraSupported || string.IsNullOrWhiteSpace(_laptopAuraPath))
            return (false, "Controlador Aura RGB interno do notebook não detectado via USB HID.");

        try
        {
            var dev = DeviceList.Local.GetHidDevices(AsusVendorId)
                .FirstOrDefault(d => string.Equals(d.DevicePath, _laptopAuraPath, StringComparison.OrdinalIgnoreCase));
            if (dev is null)
                return (false, "Controlador Aura do notebook não está acessível no momento.");

            byte speedByte = speedIdx switch { 0 => 0xE1, 2 => 0xEB, _ => 0xE6 };
            byte[] msg = new byte[17];
            msg[0] = AuraReportId;
            msg[1] = 0xB3;
            msg[2] = 0x00;
            msg[3] = (byte)Math.Clamp(mode, 0, 12);
            msg[4] = r;
            msg[5] = g;
            msg[6] = b;
            msg[7] = speedByte;
            msg[8] = 0x00;
            msg[9] = (r == 0 && g == 0 && b == 0) ? (byte)0xFF : (mode == 1 ? (byte)0x01 : (byte)0x00);

            using var stream = dev.Open();
            stream.SetFeature(msg);
            stream.SetFeature(new byte[] { AuraReportId, 0xB5, 0x00, 0x00, 0x00 });
            stream.SetFeature(new byte[] { AuraReportId, 0xB4 });

            return (true, "Iluminação Aura RGB do teclado do notebook atualizada.");
        }
        catch (Exception ex)
        {
            return (false, $"Não foi possível gravar o modo Aura do notebook: {ex.Message}");
        }
    }

    private static byte[]? ExchangeHid(AsusPeripheralDevice dev, byte[] packet)
    {
        var hid = DeviceList.Local.GetHidDevices(dev.VendorId, dev.ProductId)
            .FirstOrDefault(x => string.Equals(x.DevicePath, dev.DevicePath, StringComparison.OrdinalIgnoreCase));
        if (hid is null) return null;

        byte[] outBuf = new byte[dev.PacketSize];
        Array.Copy(packet, outBuf, Math.Min(packet.Length, outBuf.Length));

        var cfg = new OpenConfiguration();
        cfg.SetOption(OpenOption.Interruptible, true);
        cfg.SetOption(OpenOption.Exclusive, false);

        using var stream = hid.Open(cfg);
        stream.ReadTimeout = 350;
        stream.WriteTimeout = 350;

        stream.Write(outBuf);
        byte[] resp = new byte[dev.PacketSize];
        int read = stream.Read(resp, 0, resp.Length);
        if (read <= 2) return null;
        if (resp[1] == 0xFF && resp[2] == 0xAA) return null;
        return resp;
    }

    public void Dispose()
    {
        try { DeviceList.Local.Changed -= OnHidDeviceListChanged; } catch { }
        _debounceTimer?.Stop();
        _debounceTimer?.Dispose();
        _debounceTimer = null;
    }
}
