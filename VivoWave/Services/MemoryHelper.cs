using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace VivoWave.Services;

/// <summary>
/// Reduz severamente o consumo de memória RAM residente e compacta o heap gerenciado (incluindo LOH)
/// ao inicializar minimizado, fechar a janela para a bandeja ou retornar do overlay.
/// </summary>
public static class MemoryHelper
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr proc, nint min, nint max);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private static int _trimRunning;
    private static System.Threading.Timer? _idleTimer;

    public static void TrimWorkingSet(bool compactManagedHeap = true, int delayMs = 0)
    {
        Task.Run(async () =>
        {
            if (delayMs > 0)
            {
                try { await Task.Delay(delayMs).ConfigureAwait(false); }
                catch { return; }
            }

            if (Interlocked.CompareExchange(ref _trimRunning, 1, 0) != 0)
                return;

            try
            {
                if (compactManagedHeap)
                {
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                    GC.WaitForPendingFinalizers();
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                }

                using var proc = Process.GetCurrentProcess();
                SetProcessWorkingSetSize(proc.Handle, -1, -1);
                EmptyWorkingSet(proc.Handle);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _trimRunning, 0);
            }
        });
    }

    public static void StartIdleTrayWatchdog(Func<bool> isIdleInTray)
    {
        StopIdleTrayWatchdog();
        _idleTimer = new System.Threading.Timer(_ =>
        {
            try
            {
                if (!isIdleInTray())
                    return;

                using var proc = Process.GetCurrentProcess();
                if (proc.WorkingSet64 > 24L * 1024L * 1024L)
                {
                    TrimWorkingSet(compactManagedHeap: proc.PrivateMemorySize64 > 38L * 1024L * 1024L, delayMs: 0);
                }
            }
            catch { }
        }, null, TimeSpan.FromSeconds(45), TimeSpan.FromSeconds(45));
    }

    public static void StopIdleTrayWatchdog()
    {
        var t = Interlocked.Exchange(ref _idleTimer, null);
        t?.Dispose();
    }
}
