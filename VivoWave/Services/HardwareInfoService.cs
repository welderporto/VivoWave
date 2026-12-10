using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;

namespace VivoWave.Services;

public sealed record SystemHardwareInfo(
    string Manufacturer,
    string RawModel,
    string DisplayModel,
    string BiosVersion,
    string CpuName,
    string GpuName,
    int TotalRamGb,
    bool IsAsus,
    bool IsAmdCpu,
    bool IsIntelCpu)
{
    public string ShortSubtitle => string.IsNullOrWhiteSpace(DisplayModel) ? "Notebook ASUS" : DisplayModel;

    public string TechnicalSubtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(CpuName)) parts.Add(CpuName);
            if (!string.IsNullOrWhiteSpace(GpuName)) parts.Add(GpuName);
            if (TotalRamGb > 0) parts.Add($"{TotalRamGb} GB RAM");
            if (!string.IsNullOrWhiteSpace(BiosVersion)) parts.Add($"BIOS {BiosVersion}");
            return parts.Count > 0 ? string.Join(" • ", parts) : ShortSubtitle;
        }
    }
}

/// <summary>
/// Detecta fabricante, modelo ASUS, versão da BIOS, processador e memória para adaptar
/// a interface e os recursos conforme o notebook sem nomes fixos de um único modelo.
/// </summary>
public static class HardwareInfoService
{
    public static SystemHardwareInfo Detect()
    {
        string manufacturer = string.Empty;
        string rawModel = string.Empty;
        string biosVersion = string.Empty;
        string cpuName = string.Empty;
        string gpuName = string.Empty;
        int totalRamGb = 0;

        try
        {
            using var cs = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem");
            foreach (ManagementObject obj in cs.Get())
            {
                using (obj)
                {
                    manufacturer = (obj["Manufacturer"]?.ToString() ?? string.Empty).Trim();
                    rawModel = (obj["Model"]?.ToString() ?? string.Empty).Trim();
                    if (ulong.TryParse(obj["TotalPhysicalMemory"]?.ToString(), out ulong bytes) && bytes > 0)
                        totalRamGb = (int)Math.Max(1, Math.Round(bytes / (1024.0 * 1024.0 * 1024.0)));
                    break;
                }
            }
        }
        catch { }

        try
        {
            using var bios = new ManagementObjectSearcher(@"root\CIMV2", "SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
            foreach (ManagementObject obj in bios.Get())
            {
                using (obj)
                {
                    biosVersion = (obj["SMBIOSBIOSVersion"]?.ToString() ?? string.Empty).Trim();
                    break;
                }
            }
        }
        catch { }

        try
        {
            using var cpu = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Name FROM Win32_Processor");
            foreach (ManagementObject obj in cpu.Get())
            {
                using (obj)
                {
                    cpuName = CleanCpuName(obj["Name"]?.ToString() ?? string.Empty);
                    if (!string.IsNullOrWhiteSpace(cpuName)) break;
                }
            }
        }
        catch { }

        try
        {
            var gpus = new List<string>();
            using var gpu = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Name FROM Win32_VideoController");
            foreach (ManagementObject obj in gpu.Get())
            {
                using (obj)
                {
                    string g = (obj["Name"]?.ToString() ?? string.Empty).Trim();
                    if (!string.IsNullOrWhiteSpace(g) && !gpus.Contains(g, StringComparer.OrdinalIgnoreCase))
                        gpus.Add(g);
                }
            }
            if (gpus.Count > 0)
                gpuName = string.Join(" + ", gpus);
        }
        catch { }

        bool isAsus = manufacturer.Contains("ASUS", StringComparison.OrdinalIgnoreCase)
                   || rawModel.Contains("ASUS", StringComparison.OrdinalIgnoreCase)
                   || rawModel.Contains("Vivobook", StringComparison.OrdinalIgnoreCase)
                   || rawModel.Contains("Zenbook", StringComparison.OrdinalIgnoreCase)
                   || rawModel.Contains("TUF", StringComparison.OrdinalIgnoreCase)
                   || rawModel.Contains("ROG", StringComparison.OrdinalIgnoreCase);

        bool isAmd = cpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                  || cpuName.Contains("Ryzen", StringComparison.OrdinalIgnoreCase);

        bool isIntel = cpuName.Contains("Intel", StringComparison.OrdinalIgnoreCase);

        string displayModel = CleanAsusModel(rawModel, isAsus);

        return new SystemHardwareInfo(
            Manufacturer: string.IsNullOrWhiteSpace(manufacturer) ? "ASUSTeK COMPUTER INC." : manufacturer,
            RawModel: rawModel,
            DisplayModel: displayModel,
            BiosVersion: biosVersion,
            CpuName: cpuName,
            GpuName: gpuName,
            TotalRamGb: totalRamGb,
            IsAsus: isAsus,
            IsAmdCpu: isAmd,
            IsIntelCpu: isIntel);
    }

    private static string CleanCpuName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string cleaned = raw.Trim();
        cleaned = cleaned.Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
                         .Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
                         .Replace(" with Radeon Graphics", "", StringComparison.OrdinalIgnoreCase);
        while (cleaned.Contains("  ", StringComparison.Ordinal))
            cleaned = cleaned.Replace("  ", " ", StringComparison.Ordinal);
        return cleaned.Trim();
    }

    private static string CleanAsusModel(string rawModel, bool isAsus)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
            return isAsus ? "Notebook ASUS" : "Notebook Windows";

        // Exemplos reais de WMI da ASUS:
        // "Vivobook_ASUSLaptop M1502YA_M1502YA" -> "ASUS Vivobook M1502YA"
        // "ASUS TUF Gaming A15 FA506QM_FA506QM" -> "ASUS TUF Gaming A15 FA506QM"
        // "ZenBook UX3402ZA_UX3402ZA"           -> "ASUS ZenBook UX3402ZA"
        string normalized = rawModel.Replace("_ASUSLaptop", "", StringComparison.OrdinalIgnoreCase)
                                    .Replace("ASUSLaptop", "", StringComparison.OrdinalIgnoreCase)
                                    .Replace('_', ' ')
                                    .Trim();

        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var deduped = new List<string>(tokens.Count);
        foreach (string tok in tokens)
        {
            if (deduped.Any(x => string.Equals(x, tok, StringComparison.OrdinalIgnoreCase)))
                continue;
            deduped.Add(tok);
        }

        string joined = string.Join(' ', deduped);
        if (string.IsNullOrWhiteSpace(joined))
            return isAsus ? "Notebook ASUS" : rawModel;

        if (!joined.StartsWith("ASUS", StringComparison.OrdinalIgnoreCase) && isAsus)
            joined = "ASUS " + joined;

        return joined;
    }
}
