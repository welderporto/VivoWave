using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VivoWave.Services;

public sealed record DiscoveredGame(string Name, string ProcessName, string Source, string? FullPath);

public sealed record AutoDetectedGame(string ProcessName, string DisplayName, string Method);

/// <summary>
/// Descobre jogos instalados (Steam, Epic, Riot, GOG, Xbox) em modo somente leitura
/// e identifica automaticamente jogos em execução via catálogo de processos e detecção de janela 3D em tela cheia.
/// </summary>
public sealed class GameDiscoveryService
{
    private static readonly HashSet<string> KnownGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "VALORANT-Win64-Shipping", "cs2", "csgo", "League of Legends", "FortniteClient-Win64-Shipping",
        "GTA5", "PlayGTAV", "RDR2", "Cyberpunk2077", "eldenring", "r5apex", "Overwatch", "dota2",
        "RocketLeague", "Minecraft.Windows", "RobloxPlayerBeta", "GenshinImpact", "StarRail",
        "ZenlessZoneZero", "Warframe.x64", "Palworld-Win64-Shipping", "bg3", "bg3_dx11", "witcher3",
        "hl2", "left4dead2", "tf_win64", "TslGame", "RainbowSix", "destiny2", "cod", "ModernWarfare",
        "bf2042", "FC24", "FC25", "FIFA23", "ForzaHorizon5", "HaloInfinite", "HollowKnight",
        "Hades", "Hades2", "Stardew Valley", "Terraria", "Celeste", "Cuphead", "DeadCells",
        "Subnautica", "Valheim", "RustClient", "DayZ_x64", "EscapeFromTarkov", "PathOfExileSteam",
        "PathOfExile", "Diablo IV", "Wow", "ffxiv_dx11", "BlackDesert64", "LOSTARK", "Brawlhalla",
        "FallGuys_client_game", "Among Us", "Phasmophobia", "Lethal Company", "Content Warning",
        "eurotrucks2", "amtrucks", "AssettoCorsa", "acs", "BeamNG.drive.x64", "F1_24",
        "NeedForSpeedUnbound", "HorizonZeroDawn", "GodOfWar", "Spider-Man", "Sekiro", "DarkSoulsIII",
        "RE4", "re2", "re8", "MonsterHunterWorld", "MonsterHunterRise", "DOOMEternalx64vk",
        "Control_DX12", "AlanWake2", "Starfield", "SkyrimSE", "Fallout4", "CivilizationVI",
        "Cities2", "Sims4_x64", "TS4_x64", "Factorio", "RimWorldWin64",
        "Satisfactory-Win64-Shipping", "FSD-Win64-Shipping", "Helldivers2",
        "Marvel-Win64-Shipping", "Deadlock", "project8"
    };

    private static readonly HashSet<string> NonGameForegroundExclusions = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "chrome", "msedge", "firefox", "opera", "brave", "vivaldi",
        "vlc", "mpv", "potplayermini64", "wmplayer", "Video.UI", "PhotosApp",
        "POWERPNT", "WINWORD", "EXCEL", "Code", "devenv", "Antigravity", "mstsc",
        "obs64", "Discord", "Spotify", "Teams", "ms-teams", "Zoom", "Telegram", "WhatsApp",
        "WindowsTerminal", "cmd", "powershell", "pwsh", "Taskmgr", "ApplicationFrameHost",
        "ShellExperienceHost", "SearchHost", "LockApp", "VivoWave", "VivoWave"
    };

    private static readonly string[] ExcludedExeTokens =
    {
        "unins", "setup", "redist", "vcredist", "dxsetup", "crash", "unitycrash",
        "easyanticheat", "battleye", "launcher", "updater", "helper", "report", "dotnet"
    };

    private static readonly string[] GraphicsModules =
    {
        "d3d12.dll", "d3d11.dll", "d3d10.dll", "d3d9.dll", "vulkan-1.dll",
        "opengl32.dll", "UnityPlayer.dll"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);

    public AutoDetectedGame? DetectRunningGameProcess(IEnumerable<string> runningProcessNames)
    {
        // 1. Catálogo de executáveis conhecidos (rápido e funciona mesmo com anti-cheat)
        foreach (string proc in runningProcessNames)
        {
            if (KnownGameProcesses.Contains(proc))
            {
                return new AutoDetectedGame(proc, proc, "Catalogo");
            }
        }

        // 2. Detecção em tempo real por janela em tela cheia usando APIs 3D (DX9/11/12, Vulkan, OpenGL, Unity)
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;

            _ = GetWindowThreadProcessId(hwnd, out int pid);
            if (pid <= 4) return null;

            using var proc = Process.GetProcessById(pid);
            string procName = proc.ProcessName;
            if (NonGameForegroundExclusions.Contains(procName))
                return null;

            if (!IsFullscreenOnMonitor(hwnd))
                return null;

            if (HasGraphicsApiModule(proc))
            {
                return new AutoDetectedGame(procName, procName, "Tela Cheia 3D");
            }
        }
        catch { }

        return null;
    }

    private static bool IsFullscreenOnMonitor(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out RECT win)) return false;
        IntPtr hMon = MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST
        if (hMon == IntPtr.Zero) return false;

        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(hMon, ref mi)) return false;

        int monW = Math.Max(1, mi.rcMonitor.Right - mi.rcMonitor.Left);
        int monH = Math.Max(1, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
        int winW = win.Right - win.Left;
        int winH = win.Bottom - win.Top;

        return winW >= monW * 0.98 && winH >= monH * 0.98;
    }

    private static bool HasGraphicsApiModule(Process proc)
    {
        try
        {
            foreach (ProcessModule m in proc.Modules)
            {
                string mod = m.ModuleName ?? string.Empty;
                if (GraphicsModules.Any(g => string.Equals(g, mod, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
        }
        catch { }
        return false;
    }

    public List<DiscoveredGame> ScanInstalledGames()
    {
        var results = new List<DiscoveredGame>();
        var seenProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(DiscoveredGame item)
        {
            string norm = EcoQoSService.NormalizeName(item.ProcessName);
            if (string.IsNullOrWhiteSpace(norm) || seenProcs.Contains(norm))
                return;
            seenProcs.Add(norm);
            results.Add(item with { ProcessName = norm + ".exe" });
        }

        foreach (var g in ScanSteamGames()) TryAdd(g);
        foreach (var g in ScanEpicGames()) TryAdd(g);
        foreach (var g in ScanRiotGames()) TryAdd(g);
        foreach (var g in ScanGogGames()) TryAdd(g);
        foreach (var g in ScanXboxGames()) TryAdd(g);

        return results.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<DiscoveredGame> ScanSteamGames()
    {
        var list = new List<DiscoveredGame>();
        try
        {
            string? steamPath = null;
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
            {
                steamPath = key?.GetValue("SteamPath")?.ToString()?.Replace('/', '\\');
            }
            if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath))
                steamPath = @"C:\Program Files (x86)\Steam";
            if (!Directory.Exists(steamPath)) return list;

            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
            string vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                string txt = File.ReadAllText(vdfPath);
                foreach (Match m in Regex.Matches(txt, "\"path\"\\s+\"([^\"]+)\""))
                {
                    string lib = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (Directory.Exists(lib)) libraries.Add(lib);
                }
            }

            foreach (string lib in libraries)
            {
                string steamApps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(steamApps)) continue;

                foreach (string acf in Directory.GetFiles(steamApps, "appmanifest_*.acf"))
                {
                    try
                    {
                        string content = File.ReadAllText(acf);
                        string name = Regex.Match(content, "\"name\"\\s+\"([^\"]+)\"").Groups[1].Value;
                        string installDir = Regex.Match(content, "\"installdir\"\\s+\"([^\"]+)\"").Groups[1].Value;
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installDir)) continue;
                        if (name.Contains("Steamworks", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Proton", StringComparison.OrdinalIgnoreCase)) continue;

                        string gameFolder = Path.Combine(steamApps, "common", installDir);
                        string? bestExe = FindBestExecutable(gameFolder, name);
                        if (bestExe is not null)
                            list.Add(new DiscoveredGame(name, Path.GetFileName(bestExe), "Steam", bestExe));
                    }
                    catch { }
                }
            }
        }
        catch { }
        return list;
    }

    private static IEnumerable<DiscoveredGame> ScanEpicGames()
    {
        var list = new List<DiscoveredGame>();
        try
        {
            string dir = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
            if (!Directory.Exists(dir)) return list;

            foreach (string file in Directory.GetFiles(dir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    var root = doc.RootElement;
                    string? name = root.TryGetProperty("DisplayName", out var nEl) ? nEl.GetString() : null;
                    string? loc = root.TryGetProperty("InstallLocation", out var lEl) ? lEl.GetString() : null;
                    string? launch = root.TryGetProperty("LaunchExecutable", out var eEl) ? eEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(launch)) continue;

                    string? fullPath = (!string.IsNullOrWhiteSpace(loc)) ? Path.Combine(loc, launch) : launch;
                    string exeName = Path.GetFileName(launch);
                    if (!string.IsNullOrWhiteSpace(exeName) && exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        list.Add(new DiscoveredGame(name, exeName, "Epic Games", fullPath));
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    private static IEnumerable<DiscoveredGame> ScanRiotGames()
    {
        var list = new List<DiscoveredGame>();
        try
        {
            string riotRoot = @"C:\Riot Games";
            if (Directory.Exists(Path.Combine(riotRoot, "VALORANT")))
            {
                list.Add(new DiscoveredGame("VALORANT", "VALORANT-Win64-Shipping.exe", "Riot Games", null));
            }
            if (Directory.Exists(Path.Combine(riotRoot, "League of Legends")))
            {
                list.Add(new DiscoveredGame("League of Legends", "League of Legends.exe", "Riot Games", null));
            }
        }
        catch { }
        return list;
    }

    private static IEnumerable<DiscoveredGame> ScanGogGames()
    {
        var list = new List<DiscoveredGame>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
            if (root is null) return list;

            foreach (string subName in root.GetSubKeyNames())
            {
                try
                {
                    using var sub = root.OpenSubKey(subName);
                    string? name = sub?.GetValue("gameName")?.ToString();
                    string? exe = sub?.GetValue("exe")?.ToString();
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(exe))
                        list.Add(new DiscoveredGame(name, Path.GetFileName(exe), "GOG", exe));
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    private static IEnumerable<DiscoveredGame> ScanXboxGames()
    {
        var list = new List<DiscoveredGame>();
        foreach (string driveRoot in new[] { @"C:\XboxGames", @"D:\XboxGames" })
        {
            try
            {
                if (!Directory.Exists(driveRoot)) continue;
                foreach (string dir in Directory.GetDirectories(driveRoot))
                {
                    string title = Path.GetFileName(dir);
                    string? best = FindBestExecutable(dir, title);
                    if (best is not null)
                        list.Add(new DiscoveredGame(title, Path.GetFileName(best), "Xbox", best));
                }
            }
            catch { }
        }
        return list;
    }

    private static string? FindBestExecutable(string folder, string gameName)
    {
        if (!Directory.Exists(folder)) return null;

        var candidates = new List<FileInfo>();
        try
        {
            foreach (string f in Directory.GetFiles(folder, "*.exe", SearchOption.TopDirectoryOnly))
                candidates.Add(new FileInfo(f));

            // Verifica um nível abaixo e Binaries\Win64 (comum na Unreal Engine)
            foreach (string sub in Directory.GetDirectories(folder))
            {
                string subName = Path.GetFileName(sub);
                if (subName.StartsWith("_") || subName.Equals("Redist", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string f in Directory.GetFiles(sub, "*.exe", SearchOption.TopDirectoryOnly))
                    candidates.Add(new FileInfo(f));

                string win64 = Path.Combine(sub, "Binaries", "Win64");
                if (Directory.Exists(win64))
                {
                    foreach (string f in Directory.GetFiles(win64, "*.exe", SearchOption.TopDirectoryOnly))
                        candidates.Add(new FileInfo(f));
                }
            }
        }
        catch { }

        return candidates
            .Where(fi =>
            {
                string n = Path.GetFileNameWithoutExtension(fi.Name);
                return !ExcludedExeTokens.Any(tok => n.Contains(tok, StringComparison.OrdinalIgnoreCase));
            })
            .OrderByDescending(fi => KnownGameProcesses.Contains(Path.GetFileNameWithoutExtension(fi.Name)))
            .ThenByDescending(fi => fi.Name.Contains(gameName.Split(' ')[0], StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(fi => fi.Length)
            .Select(fi => fi.FullName)
            .FirstOrDefault();
    }
}
