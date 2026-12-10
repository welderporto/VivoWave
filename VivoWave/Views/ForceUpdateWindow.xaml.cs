using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using VivoWave.Services;
using Wpf.Ui.Controls;

namespace VivoWave.Views;

public partial class ForceUpdateWindow : FluentWindow
{
    private readonly UpdateCheckResult _update;
    private bool _downloading;

    public bool LaunchedInstaller { get; private set; }

    public ForceUpdateWindow(UpdateCheckResult update)
    {
        _update = update;
        InitializeComponent();
        VersionsSubtitleText.Text = $"Versão instalada: {update.CurrentVersion}  ->  Nova versão obrigatória: {update.LatestVersion}";
    }

    private async void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        if (_downloading) return;

        string downloadUrl = string.IsNullOrWhiteSpace(_update.SetupDownloadUrl)
            ? $"https://github.com/welderporto/VivoWave/releases/download/v{_update.LatestVersion}/VivoWave-Setup-{_update.LatestVersion}.exe"
            : _update.SetupDownloadUrl;

        _downloading = true;
        UpdateNowBtn.IsEnabled = false;
        ExitBtn.IsEnabled = false;
        DownloadProgressPanel.Visibility = Visibility.Visible;
        DownloadProgressBar.Value = 0;
        DownloadStatusText.Text = $"Baixando VivoWave-Setup-{_update.LatestVersion}.exe...";

        try
        {
            string tempDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VivoWave",
                "Updates");
            Directory.CreateDirectory(tempDir);
            string destPath = Path.Combine(tempDir, $"VivoWave-Setup-{_update.LatestVersion}.exe");

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"VivoWave/{_update.CurrentVersion}");

            using var resp = await http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();

            long? total = resp.Content.Headers.ContentLength;
            await using (var remote = await resp.Content.ReadAsStreamAsync())
            await using (var local = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await remote.ReadAsync(buffer)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, read));
                    downloaded += read;
                    if (total is > 0)
                    {
                        double pct = Math.Clamp(downloaded * 100.0 / total.Value, 0, 100);
                        DownloadProgressBar.Value = pct;
                        DownloadStatusText.Text = $"Baixando atualizador ({pct:F0}%) — {downloaded / (1024.0 * 1024.0):F1} MB / {total.Value / (1024.0 * 1024.0):F1} MB";
                    }
                    else
                    {
                        DownloadStatusText.Text = $"Baixando atualizador — {downloaded / (1024.0 * 1024.0):F1} MB";
                    }
                }
            }

            if (new FileInfo(destPath).Length < 1_000_000)
                throw new InvalidDataException("Arquivo baixado incompleto.");

            DownloadProgressBar.Value = 100;
            DownloadStatusText.Text = "Iniciando instalador oficial...";

            Process.Start(new ProcessStartInfo(destPath) { UseShellExecute = true });
            LaunchedInstaller = true;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            DownloadStatusText.Text = $"Não foi possível baixar automaticamente ({ex.Message}). Use 'Abrir no GitHub' para baixar manualmente.";
            OpenUrl(_update.ReleaseUrl);
            UpdateNowBtn.IsEnabled = true;
            ExitBtn.IsEnabled = true;
            _downloading = false;
        }
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        OpenUrl(_update.ReleaseUrl);
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        if (AppState.Instance.AsusServices.HasPausedMyAsusServices())
            AppState.Instance.DeactivateExclusiveMode();

        DialogResult = false;
        Close();
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }
}
