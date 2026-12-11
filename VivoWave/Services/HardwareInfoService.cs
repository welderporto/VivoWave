using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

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
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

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
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
                totalRamGb = (int)Math.Max(1, Math.Round(mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0)));
        }
        catch { }

        try
        {
            using var biosKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            if (biosKey is not null)
            {
                manufacturer = (biosKey.GetValue("SystemManufacturer")?.ToString() ?? string.Empty).Trim();
                rawModel = (biosKey.GetValue("SystemProductName")?.ToString() ?? string.Empty).Trim();
                biosVersion = (biosKey.GetValue("BIOSVersion")?.ToString() ?? string.Empty).Trim();
            }
        }
        catch { }

        if (string.IsNullOrWhiteSpace(manufacturer) || string.IsNullOrWhiteSpace(rawModel))
        {
            try
            {
                using var sysInfo = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SystemInformation");
                if (sysInfo is not null)
                {
                    if (string.IsNullOrWhiteSpace(manufacturer))
                        manufacturer = (sysInfo.GetValue("SystemManufacturer")?.ToString() ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(rawModel))
                        rawModel = (sysInfo.GetValue("SystemProductName")?.ToString() ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(biosVersion))
                        biosVersion = (sysInfo.GetValue("BIOSVersion")?.ToString() ?? string.Empty).Trim();
                }
            }
            catch { }
        }

        try
        {
            using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (cpuKey is not null)
                cpuName = CleanCpuName(cpuKey.GetValue("ProcessorNameString")?.ToString() ?? string.Empty);
        }
        catch { }

        try
        {
            var gpus = new List<string>();
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls is not null)
            {
                foreach (string subName in cls.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !char.IsDigit(subName[0])) continue;
                    using var sub = cls.OpenSubKey(subName);
                    string desc = (sub?.GetValue("DriverDesc")?.ToString() ?? string.Empty).Trim();
                    if (!string.IsNullOrWhiteSpace(desc) &&
                        !desc.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase) &&
                        !gpus.Contains(desc, StringComparer.OrdinalIgnoreCase))
                    {
                        gpus.Add(desc);
                    }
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
