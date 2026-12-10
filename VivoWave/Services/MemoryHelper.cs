using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VivoWave.Services;

/// <summary>
/// Reduz o consumo de memória RAM residente ao minimizar o aplicativo para a bandeja.
/// </summary>
public static class MemoryHelper
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr proc, nint min, nint max);

    public static void TrimWorkingSet()
    {
        Task.Run(() =>
        {
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
                using var proc = Process.GetCurrentProcess();
                SetProcessWorkingSetSize(proc.Handle, -1, -1);
            }
            catch { }
        });
    }
}
