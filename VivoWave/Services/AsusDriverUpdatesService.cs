using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VivoWave.Services;

public enum DriverUpdateStatus
{
    UnknownLocal = 0,
    UpToDate = 1,
    UpdateAvailable = 2,
    StoreApp = 3
}

public sealed record AsusDriverItem(
    string Category,
    string FriendlyCategory,
    string Title,
    string ReleaseDate,
    string OfficialVersion,
    string InstalledVersion,
    string DownloadUrl,
    DriverUpdateStatus Status,
    bool IsBios,
    string PurposeDescription)
{
    public bool IsUpdateAvailable => Status == DriverUpdateStatus.UpdateAvailable;

    public string StatusLabel => Status switch
    {
        DriverUpdateStatus.UpdateAvailable => "Atualização disponível",
        DriverUpdateStatus.UpToDate => "Atualizado",
        DriverUpdateStatus.StoreApp => "Via Microsoft Store",
        _ => "Verificação manual"
    };

    public string StatusBadgeBg => Status switch
    {
        DriverUpdateStatus.UpdateAvailable => "#33EF4444",
        DriverUpdateStatus.UpToDate => "#2622C55E",
        DriverUpdateStatus.StoreApp => "#2638BDF8",
        _ => "#2264748B"
    };

    public string StatusBadgeFg => Status switch
    {
        DriverUpdateStatus.UpdateAvailable => "#F87171",
        DriverUpdateStatus.UpToDate => "#4ADE80",
        DriverUpdateStatus.StoreApp => "#38BDF8",
        _ => "#94A3B8"
    };

    public string VersionLine => Status switch
    {
        DriverUpdateStatus.StoreApp => "Versão gerenciada pela Microsoft Store",
        _ when InstalledVersion == "--" => $"Oficial: {OfficialVersion} · Local: não detectada",
        _ => $"Oficial: {OfficialVersion} · Instalada: {InstalledVersion}"
    };

    public string ActionButtonText => Status switch
    {
        DriverUpdateStatus.UpdateAvailable => "Baixar atualização",
        DriverUpdateStatus.StoreApp => "Abrir link",
        _ => "Baixar"
    };
}

public sealed record AsusDriverCheckResult(
    bool Success,
    string ModelCode,
    string BiosVersion,
    int UpdateCount,
    int UpToDateCount,
    int ManualCount,
    string Summary,
    List<AsusDriverItem> Items);

/// <summary>
/// Verifica atualizações oficiais de BIOS e Drivers diretamente na WebAPI da ASUS
/// para o modelo detectado, explica a função de cada pacote e compara com o inventário local.
/// </summary>
public sealed class AsusDriverUpdatesService
{
    private static readonly HttpClient Http = CreateClient();

    private static readonly string[] BloatSkipTitles =
    {
        "Armoury Crate", "MyASUS", "ASUS Smart Display Control", "Aura Wallpaper",
        "Virtual Pet", "Aura Creator", "GameFirst", "Virtual Assistant"
    };

    public AsusDriverCheckResult? LastResult { get; private set; }

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(18) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VivoWave/1.0.1");
        return client;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    private static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 2 };
    private static readonly DEVPROPKEY DEVPKEY_Device_HardwareIds = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 3 };
    private static readonly DEVPROPKEY DEVPKEY_Device_DriverVersion = new() { fmtid = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), pid = 3 };
    private static readonly DEVPROPKEY DEVPKEY_Device_ExtendedConfigurationIds = new() { fmtid = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), pid = 15 };

    private const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;
    private const int CR_BUFFER_SMALL = 0x1A;

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string? pszFilter, char[] Buffer, uint BufferLen, uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("CfgMgr32.dll")]
    private static extern int CM_Get_DevNode_PropertyW(uint dnDevInst, in DEVPROPKEY PropertyKey, out uint PropertyType,
        byte[]? PropertyBuffer, ref uint PropertyBufferSize, uint ulFlags);

    private sealed record LocalDriverEntry(string MatchId, string Version, bool IsExtension, string Description);

    public async Task<AsusDriverCheckResult> CheckUpdatesAsync(SystemHardwareInfo hw, bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && LastResult is { Success: true } cached)
            return cached;

        var (modelCode, localBiosNum) = ExtractModelAndBios(hw);
        if (string.IsNullOrWhiteSpace(modelCode))
        {
            return new AsusDriverCheckResult(
                false, "", hw.BiosVersion, 0, 0, 0,
                "Não foi possível identificar o código exato deste notebook para consultar os drivers na ASUS.",
                new());
        }

        bool isRog = hw.RawModel.Contains("ROG", StringComparison.OrdinalIgnoreCase)
                  || hw.RawModel.Contains("Zephyrus", StringComparison.OrdinalIgnoreCase)
                  || hw.RawModel.Contains("Strix", StringComparison.OrdinalIgnoreCase)
                  || hw.RawModel.Contains("Flow", StringComparison.OrdinalIgnoreCase)
                  || hw.RawModel.Contains("Ally", StringComparison.OrdinalIgnoreCase);
        string rogParam = isRog ? "&systemCode=rog" : string.Empty;

        string biosUrl = $"https://rog.asus.com/support/webapi/product/GetPDBIOS?website=global&model={Uri.EscapeDataString(modelCode)}&cpu={Uri.EscapeDataString(modelCode)}{rogParam}";
        string drvUrl = $"https://rog.asus.com/support/webapi/product/GetPDDrivers?website=global&model={Uri.EscapeDataString(modelCode)}&cpu={Uri.EscapeDataString(modelCode)}&osid=52{rogParam}";

        try
        {
            var biosTask = FetchApiGroupAsync(biosUrl, isBios: true, ct);
            var drvTask = FetchApiGroupAsync(drvUrl, isBios: false, ct);
            var invTask = Task.Run(BuildLocalInventory, ct);

            await Task.WhenAll(biosTask, drvTask, invTask);

            var biosRaw = await biosTask;
            var drvRaw = await drvTask;
            var inventory = await invTask;

            var results = new List<AsusDriverItem>(biosRaw.Count + drvRaw.Count);

            foreach (var b in biosRaw)
            {
                bool isSystemBiosPackage =
                    !b.Title.Contains("Firmware", StringComparison.OrdinalIgnoreCase) &&
                    !b.Title.Contains("SSD", StringComparison.OrdinalIgnoreCase) &&
                    !b.Title.Contains("MCU", StringComparison.OrdinalIgnoreCase);

                var status = DriverUpdateStatus.UnknownLocal;
                string installed = "--";
                if (isSystemBiosPackage && !string.IsNullOrWhiteSpace(localBiosNum))
                {
                    installed = localBiosNum;
                    if (int.TryParse(b.Version, out int officialInt) &&
                        int.TryParse(localBiosNum, out int localInt))
                    {
                        status = officialInt > localInt ? DriverUpdateStatus.UpdateAvailable : DriverUpdateStatus.UpToDate;
                    }
                }

                string friendlyCat = FormatFriendlyCategory(b.Category, b.Title, isBios: true);
                string purpose = DescribePurpose(friendlyCat, b.Title);
                results.Add(new AsusDriverItem(
                    b.Category, friendlyCat, b.Title, b.Date, b.Version, installed, b.Url, status, IsBios: true, purpose));
            }

            foreach (var d in drvRaw)
            {
                bool isStoreApp = d.Version.Contains("store", StringComparison.OrdinalIgnoreCase);
                string displayOfficialVer = isStoreApp ? "Microsoft Store" : d.Version;
                string? installed = isStoreApp ? null : ResolveInstalledVersion(inventory, d);

                var status = isStoreApp
                    ? DriverUpdateStatus.StoreApp
                    : DriverUpdateStatus.UnknownLocal;

                if (!isStoreApp && installed is not null &&
                    Version.TryParse(CleanVersion(d.Version), out var sv) &&
                    Version.TryParse(CleanVersion(installed), out var iv))
                {
                    status = sv > iv ? DriverUpdateStatus.UpdateAvailable : DriverUpdateStatus.UpToDate;
                }

                string friendlyCat = FormatFriendlyCategory(d.Category, d.Title, isBios: false);
                string purpose = DescribePurpose(friendlyCat, d.Title);
                results.Add(new AsusDriverItem(
                    d.Category, friendlyCat, d.Title, d.Date, displayOfficialVer, installed ?? "--", d.Url, status, IsBios: false, purpose));
            }

            var ordered = results
                .OrderByDescending(x => x.Status == DriverUpdateStatus.UpdateAvailable)
                .ThenBy(x => x.Status == DriverUpdateStatus.StoreApp ? 2 : x.Status == DriverUpdateStatus.UpToDate ? 1 : 0)
                .ThenByDescending(x => x.IsBios)
                .ThenBy(x => x.FriendlyCategory, StringComparer.OrdinalIgnoreCase)
                .ToList();

            int updates = ordered.Count(x => x.Status == DriverUpdateStatus.UpdateAvailable);
            int upToDate = ordered.Count(x => x.Status == DriverUpdateStatus.UpToDate);
            int manual = ordered.Count - updates - upToDate;

            string summary = ordered.Count == 0
                ? $"A ASUS não retornou pacotes listados para o modelo {modelCode}."
                : updates > 0
                    ? $"Modelo {modelCode} (BIOS {localBiosNum}): {updates} atualização(ões) disponível(is), {upToDate} já atualizado(s)."
                    : $"Modelo {modelCode} (BIOS {localBiosNum}): tudo atualizado! Nenhuma pendência nos {upToDate} pacotes comparados ({manual} opcionais/da loja).";

            var checkRes = new AsusDriverCheckResult(true, modelCode, localBiosNum, updates, upToDate, manual, summary, ordered);
            LastResult = checkRes;
            return checkRes;
        }
        catch (Exception ex)
        {
            return new AsusDriverCheckResult(
                false, modelCode, localBiosNum, 0, 0, 0,
                $"Não foi possível consultar os servidores da ASUS agora ({ex.Message}).",
                new());
        }
    }

    private sealed record RawAsusPackage(string Category, string Title, string Version, string Date, string Url, string[] HardwareIds);

    private static async Task<List<RawAsusPackage>> FetchApiGroupAsync(string url, bool isBios, CancellationToken ct)
    {
        string json = await Http.GetStringAsync(url, ct);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Result", out var result))
            return new();

        bool empty = result.ValueKind == JsonValueKind.String
            || !result.TryGetProperty("Obj", out var objArr)
            || objArr.GetArrayLength() == 0;
        if (empty)
        {
            string fallbackUrl = url + "&tag=" + Random.Shared.Next(10, 99);
            json = await Http.GetStringAsync(fallbackUrl, ct);
            using var doc2 = JsonDocument.Parse(json);
            if (!doc2.RootElement.TryGetProperty("Result", out var r2) || !r2.TryGetProperty("Obj", out objArr))
                return new();
            return ParseGroups(objArr, isBios, ct);
        }

        return ParseGroups(result.GetProperty("Obj"), isBios, ct);
    }

    private static List<RawAsusPackage> ParseGroups(JsonElement groups, bool isBios, CancellationToken ct)
    {
        var list = new List<RawAsusPackage>();
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            string cat = group.TryGetProperty("Name", out var cn) ? cn.ToString() : (isBios ? "BIOS" : "Drivers");
            if (!group.TryGetProperty("Files", out var files)) continue;

            foreach (var file in files.EnumerateArray())
            {
                string title = file.TryGetProperty("Title", out var tEl) ? tEl.ToString().Trim() : "";
                if (string.IsNullOrWhiteSpace(title)) continue;
                if (BloatSkipTitles.Any(b => title.Contains(b, StringComparison.OrdinalIgnoreCase))) continue;

                string rawVer = file.TryGetProperty("Version", out var vEl) ? vEl.ToString().Trim() : "";
                // Remove "V" apenas quando inicia uma versão numérica (evita corromper "version" -> "ersion")
                string ver = Regex.Replace(rawVer, @"^[Vv](?=\d)", "");

                string date = file.TryGetProperty("ReleaseDate", out var dEl) ? dEl.ToString().Trim() : "";
                string dl = "";
                if (file.TryGetProperty("DownloadUrl", out var dlEl) && dlEl.TryGetProperty("Global", out var gEl))
                    dl = gEl.ToString();

                if (string.IsNullOrWhiteSpace(dl)) continue;

                string dedupeKey = $"{cat}|{title}";
                if (!seenTitles.Add(dedupeKey)) continue;

                var hwIds = new List<string>();
                if (file.TryGetProperty("HardwareInfoList", out var hwArr) && hwArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var hw in hwArr.EnumerateArray())
                    {
                        if (hw.TryGetProperty("hardwareid", out var hid))
                        {
                            string id = hid.ToString();
                            int revIdx = id.IndexOf("&REV_", StringComparison.OrdinalIgnoreCase);
                            if (revIdx > 0) id = id[..revIdx];
                            if (!string.IsNullOrWhiteSpace(id)) hwIds.Add(id);
                        }
                    }
                }

                list.Add(new RawAsusPackage(cat, title, ver, date, dl, hwIds.ToArray()));
            }
        }
        return list;
    }

    private static string FormatFriendlyCategory(string rawCat, string title, bool isBios)
    {
        if (rawCat.Contains("BIOS Update", StringComparison.OrdinalIgnoreCase))
            return "BIOS (Windows)";
        if (rawCat.Equals("BIOS", StringComparison.OrdinalIgnoreCase) || (isBios && rawCat.Contains("BIOS", StringComparison.OrdinalIgnoreCase)))
            return "BIOS";
        if (rawCat.Contains("Firmware", StringComparison.OrdinalIgnoreCase))
            return "Firmware";
        if (rawCat.Contains("Audio", StringComparison.OrdinalIgnoreCase))
            return "Áudio";
        if (rawCat.Contains("Graphic", StringComparison.OrdinalIgnoreCase))
            return "Vídeo (GPU)";
        if (rawCat.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase))
            return "Bluetooth";
        if (rawCat.Contains("Network", StringComparison.OrdinalIgnoreCase) || rawCat.Contains("Wireless", StringComparison.OrdinalIgnoreCase))
            return "Wi-Fi e Rede";
        if (rawCat.Contains("Chipset", StringComparison.OrdinalIgnoreCase))
            return "Chipset";
        if (rawCat.Contains("Pointing", StringComparison.OrdinalIgnoreCase))
            return "Touchpad";
        if (rawCat.Contains("Card Reader", StringComparison.OrdinalIgnoreCase))
            return "Leitor de Cartão";
        if (rawCat.Contains("Camera", StringComparison.OrdinalIgnoreCase))
            return "Câmera";
        if (rawCat.Contains("Biometric", StringComparison.OrdinalIgnoreCase) || title.Contains("Fingerprint", StringComparison.OrdinalIgnoreCase))
            return "Biometria";
        if (rawCat.Contains("Software", StringComparison.OrdinalIgnoreCase) || rawCat.Contains("Utility", StringComparison.OrdinalIgnoreCase))
            return "Utilitário";
        return rawCat;
    }

    private static string DescribePurpose(string friendlyCat, string title)
    {
        string t = title.ToLowerInvariant();

        if (t.Contains("ez flash"))
            return "Arquivo de atualização da placa-mãe para instalar pelo menu da BIOS (EZ Flash) via pendrive; corrige estabilidade, segurança e energia.";
        if (t.Contains("bios update") && t.Contains("windows"))
            return "Instalador automático da BIOS diretamente pelo Windows para atualizar o firmware da placa-mãe sem usar pendrive.";
        if (t.Contains("ssd") && t.Contains("firmware"))
            return "Atualização de firmware do SSD de fábrica para corrigir falhas de leitura/hibernação e melhorar confiabilidade do disco.";
        if (t.Contains("pd") && t.Contains("fw"))
            return "Firmware da porta USB-C / Power Delivery para estabilidade no carregamento e em monitores USB-C.";
        if (t.Contains("realtek") && (t.Contains("codec") || t.Contains("console")))
            return "Painel de controle dos alto-falantes e microfone (Realtek Audio Console) instalado pela Microsoft Store.";
        if (t.Contains("dts") && (t.Contains("uwp") || t.Contains("app") || t.Contains("custom")))
            return "Aplicativo e equalizador de áudio DTS da Microsoft Store para perfis de som do notebook.";
        if (t.Contains("realtek") && t.Contains("audio"))
            return "Driver principal da placa de som para funcionamento dos alto-falantes, fone P2 e microfones com efeito DTS.";
        if (t.Contains("dolby"))
            return "Extensão e calibração de som espacial Dolby para alto-falantes e fones conectados.";
        if (t.Contains("nvidia") && t.Contains("control"))
            return "Painel de configurações 3D da NVIDIA gerenciado pela Microsoft Store.";
        if (t.Contains("nvidia") || t.Contains("geforce"))
            return "Driver da placa de vídeo dedicada NVIDIA para desempenho em jogos, aceleração 3D e saída HDMI/DisplayPort.";
        if (t.Contains("amd") && (t.Contains("graphic") || t.Contains("radeon") || t.Contains("vga")))
            return "Driver de vídeo integrado AMD Radeon responsável pela tela principal, HDMI, brilho e eficiência gráfica.";
        if (t.Contains("intel") && (t.Contains("graphic") || t.Contains("vga")))
            return "Driver de vídeo integrado Intel responsável pela tela principal, aceleração de vídeo e saída de monitor.";
        if (t.Contains("chipset"))
            return "Conjunto de drivers da placa-mãe para comunicação com processador, energia ACPI, USB e controle térmico.";
        if (t.Contains("wlan") || t.Contains("wi-fi") || t.Contains("wifi") || t.Contains("wireless"))
            return "Driver da placa sem fio (Wi-Fi) para estabilidade de sinal, velocidade e economia de energia na bateria.";
        if (t.Contains("bluetooth"))
            return "Driver do rádio Bluetooth para pareamento e áudio sem fio estável com fones, mouses e controles.";
        if (t.Contains("fingerprint") || t.Contains("biometric") || t.Contains("goodix") || t.Contains("elan") || t.Contains("synaptics"))
            return "Driver do leitor biométrico / segurança Windows Hello ou sensor de entrada.";
        if (Regex.IsMatch(t, @"\blan\b") || t.Contains("ethernet"))
            return "Driver da placa de rede com fio (cabo RJ-45 / adaptador Ethernet ASUS).";
        if (t.Contains("precision touchpad") || t.Contains("touchpad"))
            return "Driver e ajustes do touchpad ASUS para gestos multitoque e rejeição de palma ao digitar.";
        if (t.Contains("system control interface"))
            return "Driver base da ASUS (ATKACPI) usado pelo VivoWave e pelo MyASUS para controlar ventoinha, bateria em 80% e teclas Fn.";
        if (t.Contains("card reader") || t.Contains("cardreader"))
            return "Driver do leitor de cartões SD/microSD integrado ao notebook.";
        if (t.Contains("camera"))
            return "Driver da webcam integrada para chamadas de vídeo e desbloqueio facial.";
        if (t.Contains("hotfix"))
            return "Correção pontual publicada pela ASUS para ajustes específicos de hardware ou energia no sistema.";

        return friendlyCat switch
        {
            "BIOS" or "BIOS (Windows)" => "Atualização oficial do firmware da placa-mãe com correções de compatibilidade e energia.",
            "Firmware" => "Atualização de firmware de componente interno do notebook.",
            "Áudio" => "Componente de som e processamento de áudio certificado para este modelo ASUS.",
            "Vídeo (GPU)" => "Driver gráfico certificado pela ASUS para estabilidade de tela e jogos.",
            "Wi-Fi e Rede" => "Driver de conectividade de rede sem fio ou cabeada para este notebook.",
            "Bluetooth" => "Driver Bluetooth para conexão estável com acessórios sem fio.",
            "Chipset" => "Drivers essenciais da placa-mãe para gerenciamento de energia e barramentos.",
            "Touchpad" => "Suporte completo a gestos e precisão do touchpad.",
            _ => "Pacote oficial listado pela ASUS para compatibilidade e estabilidade deste modelo."
        };
    }

    private static string? ResolveInstalledVersion(List<LocalDriverEntry> inventory, RawAsusPackage item)
    {
        if (item.HardwareIds.Length > 0)
        {
            var matched = inventory
                .Where(d => item.HardwareIds.Any(id => d.MatchId.Contains(id, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (matched.Count == 0) return null;

            int officialMajor = Version.TryParse(CleanVersion(item.Version), out var ov) ? ov.Major : -1;
            var pool = matched.Where(d => Version.TryParse(CleanVersion(d.Version), out var dv) && dv.Major == officialMajor).ToList();
            if (pool.Count == 0) pool = matched.Where(d => !d.IsExtension).ToList();
            if (pool.Count == 0) pool = matched;

            return pool
                .OrderByDescending(d => Version.TryParse(CleanVersion(d.Version), out var v) ? v : new Version(0, 0))
                .FirstOrDefault()?.Version;
        }

        string firstWord = item.Title.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (firstWord.Length >= 3)
        {
            return inventory
                .Where(d => d.IsExtension && d.Description.Contains(firstWord, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => Version.TryParse(CleanVersion(d.Version), out var v) ? v : new Version(0, 0))
                .FirstOrDefault()?.Version;
        }
        return null;
    }

    private static string CleanVersion(string raw)
    {
        var m = Regex.Match(raw, @"[0-9]+(\.[0-9]+){1,3}");
        return m.Success ? m.Value : raw;
    }

    private static List<LocalDriverEntry> BuildLocalInventory()
    {
        var list = new List<LocalDriverEntry>();
        try
        {
            if (CM_Get_Device_ID_List_SizeW(out uint len, null, CM_GETIDLIST_FILTER_PRESENT) == 0 && len > 0)
            {
                var buf = new char[len];
                if (CM_Get_Device_ID_ListW(null, buf, len, CM_GETIDLIST_FILTER_PRESENT) == 0)
                {
                    foreach (string devId in new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (CM_Locate_DevNodeW(out uint devInst, devId, 0) != 0) continue;

                        string? ver = PropString(GetDevNodeProperty(devInst, DEVPKEY_Device_DriverVersion));
                        if (ver is not null)
                        {
                            string desc = PropString(GetDevNodeProperty(devInst, DEVPKEY_Device_DeviceDesc)) ?? "";
                            foreach (string hwid in PropList(GetDevNodeProperty(devInst, DEVPKEY_Device_HardwareIds)))
                                list.Add(new LocalDriverEntry(hwid, ver, false, desc));
                        }

                        foreach (string ext in PropList(GetDevNodeProperty(devInst, DEVPKEY_Device_ExtendedConfigurationIds)))
                        {
                            int colon = ext.IndexOf(':');
                            if (colon < 0) continue;
                            var parts = ext[(colon + 1)..].Split(',');
                            if (parts.Length >= 2 && Version.TryParse(parts[^1], out _))
                                list.Add(new LocalDriverEntry(parts[0], parts[^1], true, ext));
                        }
                    }
                }
            }

            using var asus = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ASUS");
            if (asus is not null)
            {
                foreach (var name in asus.GetSubKeyNames())
                {
                    using var sub = asus.OpenSubKey(name);
                    if (sub?.GetValue("DisplayVersion") is string ver && Version.TryParse(ver, out _))
                        list.Add(new LocalDriverEntry("", ver, true, name));
                }
            }
        }
        catch { }

        return list;
    }

    private static byte[]? GetDevNodeProperty(uint devInst, DEVPROPKEY key)
    {
        var buffer = new byte[2048];
        uint size = (uint)buffer.Length;
        int cr = CM_Get_DevNode_PropertyW(devInst, key, out _, buffer, ref size, 0);
        if (cr == CR_BUFFER_SMALL && size > 0)
        {
            buffer = new byte[size];
            cr = CM_Get_DevNode_PropertyW(devInst, key, out _, buffer, ref size, 0);
        }
        if (cr != 0 || size == 0) return null;
        return size == buffer.Length ? buffer : buffer[..(int)size];
    }

    private static string? PropString(byte[]? buffer) =>
        buffer is null ? null : Encoding.Unicode.GetString(buffer).TrimEnd('\0');

    private static string[] PropList(byte[]? buffer) =>
        buffer is null ? Array.Empty<string>() : Encoding.Unicode.GetString(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);

    public static (string ModelCode, string BiosNumber) ExtractModelAndBios(SystemHardwareInfo hw)
    {
        string modelFromBios = string.Empty;
        string biosNum = hw.BiosVersion ?? string.Empty;
        int dot = biosNum.IndexOf('.');
        if (dot > 0)
        {
            modelFromBios = biosNum[..dot].Trim();
            biosNum = biosNum[(dot + 1)..].Trim();
        }

        if (!string.IsNullOrWhiteSpace(modelFromBios) && modelFromBios.Length >= 4)
            return (modelFromBios, biosNum);

        string raw = hw.RawModel ?? string.Empty;
        if (raw.Contains('_'))
        {
            string[] parts = raw.Split('_', StringSplitOptions.RemoveEmptyEntries);
            string candidate = parts[^1].Trim();
            if (candidate.Contains(' '))
                candidate = candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1];
            if (candidate.Length >= 4)
                return (candidate, biosNum);
        }

        var tokenMatch = Regex.Match(raw, @"\b([A-Z]{1,4}\d{3,4}[A-Z0-9]{0,4})\b");
        return (tokenMatch.Success ? tokenMatch.Groups[1].Value : raw.Trim(), biosNum);
    }
}
