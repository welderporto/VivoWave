using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VivoWave.Services;

public sealed record ProcessItemInfo(int Pid, string Name, double MemoryMb, bool IsEcoQoSApplied, string? ExecutablePath);

public sealed class EcoQoSService
{
    private static readonly ConcurrentDictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    public static void ClearIconCache() => IconCache.Clear();

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(
        IntPtr hProcess,
        int dwFlags,
        char[] lpExeName,
        ref int lpdwSize);
    private const uint PROCESS_SET_INFORMATION = 0x0200;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    private const uint NORMAL_PRIORITY_CLASS = 0x00000020;
    private const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;

    private readonly HashSet<int> _appliedPids = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess,
        int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation,
        uint processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessInformation(IntPtr hProcess, int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation, uint processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetPriorityClass(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr hProcess, uint dwPriorityClass);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    internal System.Action? ApplyTemporarily(int pid)
    {
        IntPtr process = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return null;

        uint size = (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>();
        var original = new PROCESS_POWER_THROTTLING_STATE { Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION };
        uint priority = GetPriorityClass(process);
        var eco = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED
        };
        if (!GetProcessInformation(process, ProcessPowerThrottling, ref original, size) ||
            !SetProcessInformation(process, ProcessPowerThrottling, ref eco, size))
        {
            CloseHandle(process);
            return null;
        }

        bool changedPriority = priority == NORMAL_PRIORITY_CLASS && SetPriorityClass(process, BELOW_NORMAL_PRIORITY_CLASS);
        return () =>
        {
            try
            {
                var current = new PROCESS_POWER_THROTTLING_STATE { Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION };
                if (GetProcessInformation(process, ProcessPowerThrottling, ref current, size) &&
                    (current.ControlMask & current.StateMask & PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0)
                {
                    SetProcessInformation(process, ProcessPowerThrottling, ref original, size);
                }
                if (changedPriority && GetPriorityClass(process) == BELOW_NORMAL_PRIORITY_CLASS)
                    SetPriorityClass(process, priority);
            }
            finally { CloseHandle(process); }
        };
    }

    public (bool Success, string Message) ApplyToProcess(int pid, bool enableEcoQoS)
    {
        IntPtr hProc = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            return (false, $"Sem acesso ao PID {pid} (Win32={err}). Processos protegidos/SYSTEM exigem elevação ou proteção PPL.");
        }

        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = enableEcoQoS ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u
            };

            bool okInfo = SetProcessInformation(hProc, ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            bool okPrio = SetPriorityClass(hProc, enableEcoQoS ? BELOW_NORMAL_PRIORITY_CLASS : NORMAL_PRIORITY_CLASS);

            if (okInfo)
            {
                if (enableEcoQoS) _appliedPids.Add(pid);
                else _appliedPids.Remove(pid);
                return (true, AppState.Instance.ShowTechnicalDetails
                    ? $"EcoQoS {(enableEcoQoS ? "ativado" : "desativado")} para PID {pid} (prioridade={(okPrio ? "ajustada" : "mantida")})."
                    : $"Modo economia {(enableEcoQoS ? "ativado" : "desativado")} para este aplicativo.");
            }

            return (false, AppState.Instance.ShowTechnicalDetails
                ? $"SetProcessInformation falhou para PID {pid} (Win32={Marshal.GetLastWin32Error()})."
                : "Não foi possível alterar o consumo deste processo.");
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    public int ApplyToProcessName(string processName, bool enableEcoQoS)
    {
        string normalized = NormalizeName(processName);
        int count = 0;
        foreach (var p in Process.GetProcessesByName(normalized))
        {
            try
            {
                if (ApplyToProcess(p.Id, enableEcoQoS).Success)
                    count++;
            }
            catch { }
            finally { p.Dispose(); }
        }
        return count;
    }

    public static ImageSource? TryGetAppIcon(string? exePath, string processName)
    {
        string cacheKey = !string.IsNullOrWhiteSpace(exePath) ? exePath : processName;
        if (IconCache.TryGetValue(cacheKey, out var cached))
            return cached;

        ImageSource? result = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                using var ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (ico is not null)
                {
                    var bmp = Imaging.CreateBitmapSourceFromHIcon(
                        ico.Handle,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(32, 32));
                    bmp.Freeze();
                    result = bmp;
                }
            }
        }
        catch { }

        if (IconCache.Count >= 48)
            IconCache.Clear();

        IconCache.TryAdd(cacheKey, result);
        return result;
    }

    private static string? TryGetProcessExecutablePath(int pid, char[] scratch)
    {
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return null;
        try
        {
            int size = scratch.Length;
            return QueryFullProcessImageName(hProc, 0, scratch, ref size) && size > 0
                ? new string(scratch, 0, size)
                : null;
        }
        catch { return null; }
        finally { CloseHandle(hProc); }
    }

    public List<ProcessItemInfo> GetTopProcesses(int maxCount = 80)
    {
        var list = new List<ProcessItemInfo>();
        var scratch = new char[520];
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id <= 4) continue;
                double mb = Math.Round(p.WorkingSet64 / (1024.0 * 1024.0), 1);
                string? exePath = mb >= 25.0 ? TryGetProcessExecutablePath(p.Id, scratch) : null;
                list.Add(new ProcessItemInfo(p.Id, p.ProcessName, mb, _appliedPids.Contains(p.Id), exePath));
            }
            catch { }
            finally { p.Dispose(); }
        }
        return list.OrderByDescending(x => x.MemoryMb).Take(maxCount).ToList();
    }

    public static string NormalizeName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }
}
