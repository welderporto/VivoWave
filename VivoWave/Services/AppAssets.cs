using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VivoWave.Services;

/// <summary>
/// Compartilha bitmaps congelados em resolução exata de exibição para evitar decodificações repetidas em RAM.
/// </summary>
public static class AppAssets
{
    public static ImageSource WindowIcon32 { get; } = LoadFrozenLogo(32);
    public static ImageSource Logo48 { get; } = LoadFrozenLogo(56);

    private static BitmapImage LoadFrozenLogo(int decodeWidth)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri("pack://application:,,,/Assets/vivowave.png", UriKind.Absolute);
        bmp.DecodePixelWidth = decodeWidth;
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.None;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
