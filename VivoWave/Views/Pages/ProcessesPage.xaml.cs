using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VivoWave.Models;
using VivoWave.Services;
using Wpf.Ui.Controls;

namespace VivoWave.Views.Pages;

public sealed record EcoRuleChipRow(EcoQoSRule Rule, string DisplayLabel);

public sealed record ProcessDisplayRow(
    int Pid,
    string RawName,
    string DisplayName,
    string FallbackInitial,
    ImageSource? AppIcon,
    double MemoryMb,
    double MemoryPctOfMax,
    bool IsEcoQoSApplied,
    bool IsPinned,
    string SubInfoText)
{
    public string MemoryText => MemoryMb >= 1024 ? $"{MemoryMb / 1024.0:F2} GB" : $"{MemoryMb:F0} MB";
    public Visibility IconVisibility => AppIcon is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FallbackVisibility => AppIcon is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ActiveBadgeVisibility => IsEcoQoSApplied ? Visibility.Visible : Visibility.Collapsed;
    public string PinLabel => IsPinned ? "Fixado" : "+ Fixar";
    public ControlAppearance PinAppearance => IsPinned ? ControlAppearance.Primary : ControlAppearance.Secondary;
}

public partial class ProcessesPage : Page
{
    private static readonly HashSet<string> TechnicalBackgroundProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "VivoWave", "svchost", "dwm", "csrss", "smss", "wininit", "winlogon", "services", "lsass",
        "conhost", "fontdrvhost", "sihost", "ctfmon", "audiodg", "dllhost", "taskhostw", "spoolsv",
        "SearchHost", "SearchIndexer", "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost",
        "ApplicationFrameHost", "RuntimeBroker", "backgroundTaskHost", "SystemSettings", "WidgetService",
        "Widgets", "PhoneExperienceHost", "GameBar", "GameBarFTServer", "SecurityHealthService", "MsMpEng",
        "NisSrv", "WmiPrvSE", "audiodg", "CompatTelRunner", "MoUsoCoreWorker", "TiWorker", "TrustedInstaller",
        "node", "language_server", "language_server_windows_x64", "esbuild", "git", "dotnet", "msedgewebview2"
    };

    public ProcessesPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.TechnicalDetailsChanged += OnTechChanged;
        ApplyTechText();
        RefreshRules();
        RefreshProcesses();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
        ProcsList.ItemsSource = null;
        EcoRulesChips.ItemsSource = null;
    }

    private void OnTechChanged(bool _)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(() =>
        {
            ApplyTechText();
            RefreshProcesses();
        });
    }

    private void ApplyTechText()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        HeaderTitleText.Text = tech ? "Processos & Modo de Eficiência (EcoQoS)" : "Apps em Segundo Plano";
        HeaderSubtitleText.Text = tech
            ? "Usa SetProcessInformation (ProcessPowerThrottling) do Windows 11 para reduzir consumo em segundo plano."
            : "Reduza o consumo dos aplicativos abertos quando não estiverem em foco para ganhar bateria e silêncio.";
        ShowTechnicalProcsCheck.Visibility = tech ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshRules()
    {
        var rules = AppState.Instance.Config.Current.EcoQoSProcesses
            .Select(r => new EcoRuleChipRow(r, FriendlyProcessName(r.ProcessName)))
            .ToList();
        EcoRulesChips.ItemsSource = null;
        EcoRulesChips.ItemsSource = rules;
        bool has = rules.Count > 0;
        EcoRulesChips.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        EmptyEcoRulesHint.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        ApplyAllRulesBtn.IsEnabled = has;
    }

    private void RefreshProcesses()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        bool showTechnical = tech || ShowTechnicalProcsCheck.IsChecked == true;
        string query = (SearchProcBox.Text ?? string.Empty).Trim();

        var pinnedSet = AppState.Instance.Config.Current.EcoQoSProcesses
            .Select(x => EcoQoSService.NormalizeName(x.ProcessName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var rawList = AppState.Instance.EcoQoS.GetTopProcesses(80);
        if (!showTechnical)
        {
            rawList = rawList
                .Where(p => !TechnicalBackgroundProcesses.Contains(p.Name) || pinnedSet.Contains(p.Name) || p.IsEcoQoSApplied)
                .ToList();
        }

        List<ProcessDisplayRow> rows;
        if (tech)
        {
            double maxMb = Math.Max(1.0, rawList.Select(p => p.MemoryMb).DefaultIfEmpty(1.0).Max());
            rows = rawList
                .Select(p =>
                {
                    var icon = EcoQoSService.TryGetAppIcon(p.ExecutablePath, p.Name);
                    string display = FriendlyProcessName(p.Name);
                    string initial = string.IsNullOrWhiteSpace(display) ? "A" : display[..1].ToUpperInvariant();
                    return new ProcessDisplayRow(
                        p.Pid,
                        p.Name,
                        display,
                        initial,
                        icon,
                        p.MemoryMb,
                        Math.Clamp((p.MemoryMb / maxMb) * 100.0, 3, 100),
                        p.IsEcoQoSApplied,
                        pinnedSet.Contains(p.Name),
                        $"PID {p.Pid} ({p.Name}.exe)");
                })
                .ToList();
        }
        else
        {
            var grouped = rawList
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    int count = g.Count();
                    double totalMb = g.Sum(x => x.MemoryMb);
                    bool allEco = g.All(x => x.IsEcoQoSApplied);
                    string? exe = g.Select(x => x.ExecutablePath).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                    return new
                    {
                        Key = g.Key,
                        Display = FriendlyProcessName(g.Key),
                        TotalMb = totalMb,
                        Count = count,
                        AllEco = allEco,
                        ExePath = exe
                    };
                })
                .OrderByDescending(x => x.TotalMb)
                .ToList();

            double maxMb = Math.Max(1.0, grouped.Select(g => g.TotalMb).DefaultIfEmpty(1.0).Max());
            rows = grouped
                .Select(g =>
                {
                    var icon = EcoQoSService.TryGetAppIcon(g.ExePath, g.Key);
                    string initial = string.IsNullOrWhiteSpace(g.Display) ? "A" : g.Display[..1].ToUpperInvariant();
                    string sub = g.Count > 1 ? $"({g.Count} processos)" : string.Empty;
                    return new ProcessDisplayRow(
                        0,
                        g.Key,
                        g.Display,
                        initial,
                        icon,
                        g.TotalMb,
                        Math.Clamp((g.TotalMb / maxMb) * 100.0, 3, 100),
                        g.AllEco,
                        pinnedSet.Contains(g.Key),
                        sub);
                })
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            rows = rows.Where(r =>
                r.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.RawName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        ProcsList.ItemsSource = null;
        ProcsList.ItemsSource = rows;
        EmptyProcsBox.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FriendlyProcessName(string raw) => raw.ToLowerInvariant() switch
    {
        "msedge" => "Microsoft Edge",
        "msedgewebview2" => "Edge WebView2",
        "chrome" => "Google Chrome",
        "firefox" => "Mozilla Firefox",
        "brave" => "Brave Browser",
        "opera" => "Opera",
        "explorer" => "Explorador de Arquivos",
        "discord" => "Discord",
        "spotify" => "Spotify",
        "onedrive" => "OneDrive",
        "steam" or "steamwebhelper" => "Steam",
        "chatgpt" => "ChatGPT",
        "antigravity" => "Antigravity",
        "code" => "Visual Studio Code",
        "whatsapp" or "whatsapp.root" => "WhatsApp",
        _ => raw.Length > 0 ? char.ToUpperInvariant(raw[0]) + raw[1..] : raw
    };

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshProcesses();
    private void FilterProcs_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) RefreshProcesses(); }
    private void SearchProcBox_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded) RefreshProcesses(); }

    private void ToggleManualAdd_Click(object sender, RoutedEventArgs e)
    {
        bool open = ManualAddPanel.Visibility != Visibility.Visible;
        ManualAddPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ToggleManualAddBtn.Content = open ? "Fechar campo" : "+ Digitar nome";
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        string name = EcoQoSService.NormalizeName(RuleProcBox.Text);
        if (string.IsNullOrWhiteSpace(name)) return;
        AppState.Instance.Config.Update(c =>
        {
            if (!c.EcoQoSProcesses.Any(x => string.Equals(x.ProcessName, name, StringComparison.OrdinalIgnoreCase)))
                c.EcoQoSProcesses.Add(new EcoQoSRule { ProcessName = name, Enabled = true });
        });
        RuleProcBox.Text = string.Empty;
        RefreshRules();
        RefreshProcesses();
    }

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is EcoQoSRule rule)
        {
            AppState.Instance.Config.Update(c => c.EcoQoSProcesses.Remove(rule));
            RefreshRules();
            RefreshProcesses();
        }
    }

    private void ApplyAllRules_Click(object sender, RoutedEventArgs e)
    {
        int total = 0;
        foreach (var r in AppState.Instance.Config.Current.EcoQoSProcesses.Where(x => x.Enabled))
            total += AppState.Instance.EcoQoS.ApplyToProcessName(r.ProcessName, enableEcoQoS: true);
        StatusText.Text = $"Modo economia aplicado a {total} processo(s) fixados.";
        RefreshProcesses();
    }

    private void TogglePinRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not ProcessDisplayRow info) return;
        string name = EcoQoSService.NormalizeName(info.RawName);
        if (string.IsNullOrWhiteSpace(name)) return;

        bool removed = false;
        AppState.Instance.Config.Update(c =>
        {
            var existing = c.EcoQoSProcesses.FirstOrDefault(x => string.Equals(x.ProcessName, name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                c.EcoQoSProcesses.Remove(existing);
                removed = true;
            }
            else
            {
                c.EcoQoSProcesses.Add(new EcoQoSRule { ProcessName = name, Enabled = true });
            }
        });
        RefreshRules();
        RefreshProcesses();
        StatusText.Text = removed
            ? $"{info.DisplayName} removido da lista automática."
            : $"{info.DisplayName} fixado para economia automática.";
    }

    private void EcoToggleSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch sw || sw.Tag is not ProcessDisplayRow info) return;
        bool wantEco = sw.IsChecked == true;
        if (info.Pid > 0)
        {
            StatusText.Text = AppState.Instance.EcoQoS.ApplyToProcess(info.Pid, wantEco).Message;
        }
        else
        {
            int count = AppState.Instance.EcoQoS.ApplyToProcessName(info.RawName, enableEcoQoS: wantEco);
            StatusText.Text = wantEco
                ? $"Modo economia ativado para {count} processo(s) de {info.DisplayName}."
                : $"Modo normal restaurado para {count} processo(s) de {info.DisplayName}.";
        }
        RefreshProcesses();
    }
}
