using System.Windows;
using System.Windows.Controls;
using VivoWave.Models;
using VivoWave.Services;

namespace VivoWave.Views.Pages;

public sealed record ProcessDisplayRow(int Pid, string Name, double MemoryMb, bool IsEcoQoSApplied, string ExtraLabel);

public partial class ProcessesPage : Page
{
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
            : "Coloque programas abertos em modo de economia para reduzir aquecimento e aumentar a duração da bateria.";
    }

    private void RefreshRules()
    {
        var rules = AppState.Instance.Config.Current.EcoQoSProcesses.ToList();
        EcoRulesList.ItemsSource = null;
        EcoRulesList.ItemsSource = rules;
        bool has = rules.Count > 0;
        EcoRulesList.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        EmptyEcoRulesHint.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshProcesses()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        var rows = AppState.Instance.EcoQoS.GetTopProcesses(50)
            .Select(p => new ProcessDisplayRow(
                p.Pid,
                p.Name,
                p.MemoryMb,
                p.IsEcoQoSApplied,
                tech ? $" (PID {p.Pid})" : (p.IsEcoQoSApplied ? " • Em economia" : string.Empty)))
            .ToList();

        ProcsList.ItemsSource = null;
        ProcsList.ItemsSource = rows;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshProcesses();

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
    }

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is EcoQoSRule rule)
        {
            AppState.Instance.Config.Update(c => c.EcoQoSProcesses.Remove(rule));
            RefreshRules();
        }
    }

    private void ApplyAllRules_Click(object sender, RoutedEventArgs e)
    {
        int total = 0;
        foreach (var r in AppState.Instance.Config.Current.EcoQoSProcesses.Where(x => x.Enabled))
        {
            total += AppState.Instance.EcoQoS.ApplyToProcessName(r.ProcessName, enableEcoQoS: true);
        }
        StatusText.Text = $"Modo economia aplicado a {total} aplicativo(s) da sua lista.";
        RefreshProcesses();
    }

    private void EcoOn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ProcessDisplayRow info)
        {
            StatusText.Text = AppState.Instance.EcoQoS.ApplyToProcess(info.Pid, true).Message;
            RefreshProcesses();
        }
    }

    private void EcoOff_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ProcessDisplayRow info)
        {
            StatusText.Text = AppState.Instance.EcoQoS.ApplyToProcess(info.Pid, false).Message;
            RefreshProcesses();
        }
    }
}
