using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace VivoWave.Services;

/// <summary>
/// Helpers Win32 de baixíssima alocação para listar nomes de processos, obter nome por PID
/// e verificar módulos 3D carregados sem instanciar objetos Process nem ProcessModule.
/// </summary>
internal static class NativeProcessHelper
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint TH32CS_SNAPMODULE = 0x00000008;
    private const uint TH32CS_SNAPMODULE32 = 0x00000010;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ERROR_BAD_LENGTH = 24;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MODULEENTRY32W
    {
        public uint dwSize;
        public uint th32ModuleID;
        public uint th32ProcessID;
        public uint GlblcntUsage;
        public uint ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExePath;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Module32FirstW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Module32NextW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, char[] lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static void FillRunningProcessNames(HashSet<string> target)
    {
        target.Clear();
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == INVALID_HANDLE_VALUE || snap == IntPtr.Zero)
        {
            foreach (var p in Process.GetProcesses())
            {
                try { target.Add(p.ProcessName); }
                catch { }
                finally { p.Dispose(); }
            }
            return;
        }

        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref entry))
                return;

            do
            {
                if (!string.IsNullOrWhiteSpace(entry.szExeFile))
                {
                    string name = entry.szExeFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        ? entry.szExeFile[..^4]
                        : entry.szExeFile;
                    if (!string.IsNullOrEmpty(name))
                        target.Add(name);
                }
            }
            while (Process32NextW(snap, ref entry));
        }
        finally
        {
            CloseHandle(snap);
        }
    }

    public static string? GetProcessNameByPid(int pid, char[]? scratchBuf = null)
    {
        if (pid <= 4) return null;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return null;
        try
        {
            char[] buf = scratchBuf ?? new char[520];
            int size = buf.Length;
            if (!QueryFullProcessImageNameW(hProc, 0, buf, ref size) || size <= 0)
                return null;
            return Path.GetFileNameWithoutExtension(buf.AsSpan(0, size)).ToString();
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    public static bool HasAnyModule(int pid, string[] moduleNames)
    {
        if (pid <= 4) return false;

        IntPtr snap = IntPtr.Zero;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, (uint)pid);
            if (snap != INVALID_HANDLE_VALUE && snap != IntPtr.Zero)
                break;
            if (Marshal.GetLastWin32Error() != ERROR_BAD_LENGTH)
                return false;
        }

        if (snap == INVALID_HANDLE_VALUE || snap == IntPtr.Zero)
            return false;

        try
        {
            var entry = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
            if (!Module32FirstW(snap, ref entry))
                return false;

            do
            {
                string? mod = entry.szModule;
                if (!string.IsNullOrEmpty(mod))
                {
                    for (int i = 0; i < moduleNames.Length; i++)
                    {
                        if (string.Equals(mod, moduleNames[i], StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            while (Module32NextW(snap, ref entry));
        }
        finally
        {
            CloseHandle(snap);
        }

        return false;
    }
}
