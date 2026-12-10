using System.Runtime.InteropServices;

namespace VivoWave.Services;

/// <summary>
/// Aplica escurecimento de tela sem cintilação (Flicker-Free) via rampa gama GDI Win32,
/// útil para telas OLED e leitura noturna sem alterar PWM do painel.
/// Sempre restaura 100% (neutro) ao desativar ou encerrar o aplicativo.
/// </summary>
public sealed class FlickerFreeDimmingService : IDisposable
{
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDCW(string? lpszDriver, string? lpszDevice, string? lpszOutput, IntPtr lpInitData);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool SetDeviceGammaRamp(IntPtr hdc, ushort[] lpRamp);

    [DllImport("gdi32.dll")]
    private static extern bool GetDeviceGammaRamp(IntPtr hdc, ushort[] lpRamp);

    private readonly ushort[] _baselineRamp = new ushort[256 * 3];
    private bool _hasBaseline;
    private int _currentPercent = 100;

    public int CurrentPercent => _currentPercent;

    public FlickerFreeDimmingService()
    {
        TryCaptureBaseline();
    }

    private void TryCaptureBaseline()
    {
        IntPtr dc = CreateDCW("DISPLAY", null, null, IntPtr.Zero);
        if (dc == IntPtr.Zero) return;
        try
        {
            if (GetDeviceGammaRamp(dc, _baselineRamp))
            {
                _hasBaseline = true;
            }
        }
        finally
        {
            DeleteDC(dc);
        }
    }

    public (bool Success, string Message) ApplyPercent(int percent)
    {
        int clamped = Math.Clamp(percent, 50, 100);
        IntPtr dc = CreateDCW("DISPLAY", null, null, IntPtr.Zero);
        if (dc == IntPtr.Zero)
            return (false, "Não foi possível acessar o contexto de exibição GDI para ajustar a rampa gama.");

        try
        {
            if (!_hasBaseline)
                TryCaptureBaseline();

            ushort[] ramp = new ushort[256 * 3];
            double factor = clamped / 100.0;

            if (clamped >= 100 && _hasBaseline)
            {
                Array.Copy(_baselineRamp, ramp, ramp.Length);
            }
            else
            {
                for (int i = 0; i < 256; i++)
                {
                    int val = (int)Math.Round(i * 256.0 * factor);
                    ushort uVal = (ushort)Math.Clamp(val, 0, 65535);
                    ramp[i] = uVal;
                    ramp[i + 256] = uVal;
                    ramp[i + 512] = uVal;
                }
            }

            bool ok = SetDeviceGammaRamp(dc, ramp);
            if (!ok)
                return (false, "O driver de vídeo não aceitou o ajuste de rampa gama neste monitor (HDR ou perfil colorido bloqueando gama).");

            _currentPercent = clamped;
            return (true, clamped >= 100
                ? "Escurecimento sem cintilação restaurado para 100% (padrão)."
                : $"Brilho suave sem cintilação ajustado para {clamped}%.");
        }
        finally
        {
            DeleteDC(dc);
        }
    }

    public void Dispose()
    {
        if (_currentPercent < 100)
        {
            try { ApplyPercent(100); } catch { }
        }
    }
}
