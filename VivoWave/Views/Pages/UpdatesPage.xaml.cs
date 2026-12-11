using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VivoWave.Services;
using Wpf.Ui.Controls;

namespace VivoWave.Views.Pages;

public partial class UpdatesPage : Page
{
    private string _activeFilter = "All";
    private string _appReleaseUrl = "https://github.com/welderporto/VivoWave/releases";
    private List<AsusDriverItem> _allItems = new();
    private bool _checking;

    public UpdatesPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DriversItemsControl.ItemsSource = null;
        _allItems.Clear();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hw = AppState.Instance.Hardware;
        var (modelCode, biosNum) = AsusDriverUpdatesService.ExtractModelAndBios(hw);
        AppVersionSubText.Text = $"Versão instalada: {UpdateCheckService.GetCurrentVersion()}";
        DriversModelSubText.Text = string.IsNullOrWhiteSpace(modelCode)
            ? hw.ShortSubtitle
            : $"Notebook {modelCode} · BIOS {biosNum}";

        if (UpdateCheckService.LastResult is { } cachedApp)
            ApplyAppUpdateUi(cachedApp);

        if (AppState.Instance.AsusDriverUpdates.LastResult is { } cachedDrivers)
            ApplyDriversUi(cachedDrivers);

        if (!AppState.Instance.SuppressAutoUpdateCheck &&
            (UpdateCheckService.LastResult is null || AppState.Instance.AsusDriverUpdates.LastResult is null))
        {
            await CheckAllAsync(forceRefresh: false);
        }
    }

    private async void CheckAll_Click(object sender, RoutedEventArgs e)
    {
        await CheckAllAsync(forceRefresh: true);
    }

    private async Task CheckAllAsync(bool forceRefresh)
    {
        if (_checking) return;
        _checking = true;
        CheckAllBtn.IsEnabled = false;
        DriversSummaryText.Text = "Consultando servidor oficial da ASUS e inventário local de drivers...";
        AppUpdateMessageText.Text = "Consultando última versão publicada no GitHub...";

        try
        {
            var appTask = UpdateCheckService.CheckLatestAsync();
            var drvTask = AppState.Instance.AsusDriverUpdates.CheckUpdatesAsync(AppState.Instance.Hardware, forceRefresh);

            await Task.WhenAll(appTask, drvTask);

            ApplyAppUpdateUi(await appTask);
            ApplyDriversUi(await drvTask);
        }
        finally
        {
            CheckAllBtn.IsEnabled = true;
            _checking = false;
        }
    }

    private void ApplyAppUpdateUi(UpdateCheckResult res)
    {
        _appReleaseUrl = res.ReleaseUrl;
        AppUpdateMessageText.Text = res.Message;
        OpenAppReleaseBtn.Visibility = res.UpdateAvailable ? Visibility.Visible : Visibility.Collapsed;

        if (!res.Success)
        {
            SetPill(AppStatusPill, AppStatusPillText, "Sem resposta", "#2264748B", "#94A3B8");
        }
        else if (res.UpdateAvailable)
        {
            SetPill(AppStatusPill, AppStatusPillText, $"Nova versão {res.LatestVersion}", "#330EA5E9", "#38BDF8");
        }
        else
        {
            SetPill(AppStatusPill, AppStatusPillText, "Atualizado", "#2622C55E", "#4ADE80");
        }
    }

    private void ApplyDriversUi(AsusDriverCheckResult res)
    {
        _allItems = res.Items;
        int upToDateCount = _allItems.Count(x => x.Status == DriverUpdateStatus.UpToDate);
        if (AppState.Instance.ShowTechnicalDetails || !res.Success)
        {
            DriversSummaryText.Text = res.Summary;
        }
        else if (res.UpdateCount > 0)
        {
            DriversSummaryText.Text = $"Encontramos {res.UpdateCount} pacote(s) com versão mais nova disponível.";
        }
        else
        {
            DriversSummaryText.Text = $"BIOS e drivers verificados estão em dia ({upToDateCount} em dia).";
        }

        if (!res.Success)
        {
            SetPill(DriversStatusPill, DriversStatusPillText, "Falha na consulta", "#33EF4444", "#F87171");
        }
        else if (res.UpdateCount > 0)
        {
            SetPill(DriversStatusPill, DriversStatusPillText, $"{res.UpdateCount} pendente(s)", "#33EF4444", "#F87171");
            if (_activeFilter == "All")
                _activeFilter = "Updates";
        }
        else
        {
            SetPill(DriversStatusPill, DriversStatusPillText, "Tudo atualizado", "#2622C55E", "#4ADE80");
        }

        UpdateFilterCounts();
        ApplyFilter();
    }

    private void UpdateFilterCounts()
    {
        int total = _allItems.Count;
        int updates = _allItems.Count(x => x.Status == DriverUpdateStatus.UpdateAvailable);
        int upToDate = _allItems.Count(x => x.Status == DriverUpdateStatus.UpToDate);
        int manual = total - updates - upToDate;

        FilterAllBtn.Content = $"Todos ({total})";
        FilterUpdatesBtn.Content = $"Disponíveis ({updates})";
        FilterUpToDateBtn.Content = $"Atualizados ({upToDate})";
        FilterManualBtn.Content = $"Loja e Manuais ({manual})";
    }

    private void ApplyFilter()
    {
        FilterAllBtn.Appearance = _activeFilter == "All" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        FilterUpdatesBtn.Appearance = _activeFilter == "Updates" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        FilterUpToDateBtn.Appearance = _activeFilter == "UpToDate" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        FilterManualBtn.Appearance = _activeFilter == "Manual" ? ControlAppearance.Primary : ControlAppearance.Secondary;

        string q = (SearchBox.Text ?? string.Empty).Trim();
        IEnumerable<AsusDriverItem> filtered = _activeFilter switch
        {
            "Updates" => _allItems.Where(x => x.Status == DriverUpdateStatus.UpdateAvailable),
            "UpToDate" => _allItems.Where(x => x.Status == DriverUpdateStatus.UpToDate),
            "Manual" => _allItems.Where(x => x.Status is DriverUpdateStatus.UnknownLocal or DriverUpdateStatus.StoreApp),
            _ => _allItems
        };

        if (!string.IsNullOrWhiteSpace(q))
        {
            filtered = filtered.Where(x =>
                x.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.FriendlyCategory.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.PurposeDescription.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        if (_activeFilter == "All")
        {
            filtered = filtered.OrderBy(x => x.Status switch
            {
                DriverUpdateStatus.UpdateAvailable => 0,
                DriverUpdateStatus.UpToDate => 1,
                DriverUpdateStatus.UnknownLocal => 2,
                _ => 3
            });
        }

        var list = filtered.ToList();
        DriversItemsControl.ItemsSource = list;

        if (_allItems.Count > 0 && list.Count == 0)
        {
            EmptyDriversText.Text = _activeFilter == "Updates" && string.IsNullOrWhiteSpace(q)
                ? "Nenhuma atualização pendente encontrada: sua BIOS e seus drivers principais estão em dia. Clique em 'Todos' se quiser baixar algum pacote específico."
                : "Nenhum pacote encontrado para o filtro ou termo digitado.";
            EmptyDriversCard.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyDriversCard.Visibility = Visibility.Collapsed;
        }
    }

    private static void SetPill(System.Windows.Controls.Border pill, System.Windows.Controls.TextBlock text, string label, string bgHex, string fgHex)
    {
        text.Text = label;
        pill.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(bgHex));
        text.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(fgHex));
    }

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag })
        {
            _activeFilter = tag;
            ApplyFilter();
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyFilter();
    }

    private void OpenAppRelease_Click(object sender, RoutedEventArgs e) => OpenExternalUrl(_appReleaseUrl);

    private void DownloadItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url })
            OpenExternalUrl(url);
    }

    private void OpenExternalUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Não foi possível abrir o navegador ({ex.Message}).";
        }
    }
}
