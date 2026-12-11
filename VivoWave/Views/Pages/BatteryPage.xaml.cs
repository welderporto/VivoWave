using System.Windows;
using System.Windows.Controls;
using VivoWave.Models;
using VivoWave.Services;

namespace VivoWave.Views.Pages;

public partial class BatteryPage : Page
{
    private bool _loading;

    public BatteryPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loading = true;
        var cfg = AppState.Instance.Config.Current;
        ReapplyBootToggle.IsChecked = cfg.StartupReapplyBatteryLimit;
        Custom60ValidatedCheck.IsChecked = cfg.Custom60Validated;
        CustomLimitPanel.IsEnabled = cfg.Custom60Validated;
        CustomLimitSlider.Value = Math.Clamp(cfg.BatteryLimitPct, 40, 100);
        CustomLimitValueText.Text = $"{(int)CustomLimitSlider.Value}%";

        var pState = AppState.Instance.WindowsPower.ReadCurrentState();
        int hibMins = (pState.DcHibernateIdleSeconds <= 0 || pState.DcHibernateIdleSeconds >= int.MaxValue - 60)
            ? 0
            : pState.DcHibernateIdleSeconds / 60;
        HibernateMinutesBox.Text = hibMins.ToString();
        SelectOrInsertHibernatePreset(hibMins);

        AppState.Instance.Telemetry.SnapshotUpdated += OnSnapshot;
        AppState.Instance.TechnicalDetailsChanged += OnTechChanged;
        ApplyTechText();
        if (AppState.Instance.Telemetry.Latest is { } latest) UpdateBatteryUi(latest);
        _loading = false;
    }

    private void SelectOrInsertHibernatePreset(int hibMins)
    {
        string tag = hibMins.ToString();
        foreach (ComboBoxItem item in HibernatePresetCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.Ordinal))
            {
                HibernatePresetCombo.SelectedItem = item;
                return;
            }
        }
        var custom = new ComboBoxItem { Content = $"Personalizado ({hibMins} min)", Tag = tag };
        HibernatePresetCombo.Items.Add(custom);
        HibernatePresetCombo.SelectedItem = custom;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppState.Instance.Telemetry.SnapshotUpdated -= OnSnapshot;
        AppState.Instance.TechnicalDetailsChanged -= OnTechChanged;
    }

    private void OnTechChanged(bool _)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(ApplyTechText);
    }

    private void ApplyTechText()
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        bool exclusive = AppState.Instance.IsExclusiveModeActive;
        var cfg = AppState.Instance.Config.Current;
        bool oneTime24h = cfg.OneTimeFullChargeUntilUtc > DateTime.UtcNow;

        HeaderSubtitleText.Text = tech
            ? "Monitoramento de desgaste, limite ACPI 0x00120057 (Battery Care v2) e hibernação automática em Modern Standby S0."
            : "Acompanhe saúde, desgaste, limite de carregamento e proteção contra aquecimento em suspensão.";

        LimitTitleText.Text = tech
            ? $"Limite de Carregamento Comprovado (80% / 100% — salvo: {cfg.BatteryLimitPct}%)"
            : (cfg.BatteryLimitPct < 100
                ? $"Proteção da Bateria (limite salvo: {cfg.BatteryLimitPct}%)"
                : "Proteção da Bateria (carga até 100%)");

        if (tech)
        {
            LimitHintText.Text = "Envia DEVS(0x00120057). Requer Modo Exclusivo para não ser revertido pelo ASUSOptimization.";
        }
        else if (!exclusive)
        {
            LimitHintText.Text = "Ative o Controle Completo na tela Início para que o limite não seja revertido pelo MyASUS.";
        }
        else if (oneTime24h)
        {
            LimitHintText.Text = $"Carga completa temporária (100%) ativa por 24 horas; depois volta ao limite de {cfg.BatteryLimitPct}%.";
        }
        else if (cfg.BatteryLimitPct < 100)
        {
            LimitHintText.Text = $"Carregamento limitado em {cfg.BatteryLimitPct}% para reduzir o desgaste da bateria a longo prazo.";
        }
        else
        {
            LimitHintText.Text = "Carregamento até 100% liberado (para uso contínuo na tomada, recomenda-se 80%).";
        }

        ReapplyBootSubtitleText.Text =
            $"Mantém o limite salvo ({cfg.BatteryLimitPct}%) mesmo após desligar completamente o notebook.";

        Limit80Btn.Appearance = (!oneTime24h && cfg.BatteryLimitPct == 80) ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Secondary;
        Limit100Btn.Appearance = (!oneTime24h && cfg.BatteryLimitPct >= 100) ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Secondary;
        OneTime100Btn.Appearance = oneTime24h ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Secondary;

        HibTitleText.Text = tech
            ? "Hibernação Automática S0 na Bateria (Substituto do HibernateHelper)"
            : "Hibernação Automática na Bateria";
        HibernatePresetCombo.Visibility = tech ? Visibility.Collapsed : Visibility.Visible;
        HibernateTechPanel.Visibility = tech ? Visibility.Visible : Visibility.Collapsed;

        CustomLimitExpander.Header = tech
            ? "Assistente de Validação T2 — Limite 60% / Personalizado (ATKACPI)"
            : (cfg.Custom60Validated && cfg.BatteryLimitPct != 80 && cfg.BatteryLimitPct < 100
                ? $"Limite Personalizado (ativo: {cfg.BatteryLimitPct}%)"
                : "Limite Personalizado (40% a 100%)");
    }

    private void OnSnapshot(TelemetrySnapshot snap)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() => UpdateBatteryUi(snap));
    }

    private void UpdateBatteryUi(TelemetrySnapshot s)
    {
        bool tech = AppState.Instance.ShowTechnicalDetails;
        string rate = Math.Abs(s.BatteryRateW) > 0.05 ? $"{s.BatteryRateW:+0.0;-0.0} W" : "0,0 W";
        string src = s.BatteryPowerOnline ? (tech ? "AC" : "Na tomada") : (tech ? "DC" : "Bateria");

        ChargeText.Text = s.BatteryPct is int bp ? $"{bp}%" : "-- %";
        VoltageText.Text = s.BatteryVoltageMv is int v
            ? $"{src} • {rate} • {v / 1000.0:F2} V"
            : $"{src} • {rate}";

        UpdateChargeReason(s);
        HealthText.Text = s.BatteryHealthPct is double h ? $"{h:F1}%" : "-- %";
        CapacityText.Text = (s.BatteryFullMwh is int f && s.BatteryDesignMwh is int d) ? $"{f:N0} / {d:N0} mWh" : "-- / -- mWh";
        CyclesText.Text = s.BatteryCycles is int c ? $"{c} ciclos" : "-- ciclos";
        WearText.Text = s.BatteryWearPct is double w ? $"Desgaste: {w:F1}%" : "Desgaste: -- %";
    }

    private void UpdateChargeReason(TelemetrySnapshot s)
    {
        string? msg = null;
        if (s.BatteryPct is int pct && s.BatteryPowerOnline)
        {
            var cfg = AppState.Instance.Config.Current;
            bool fullCharge = cfg.BatteryLimitPct >= 100 || cfg.OneTimeFullChargeUntilUtc > DateTime.UtcNow;
            int limit = fullCharge ? 100 : cfg.BatteryLimitPct;
            if (s.BatteryDischarging)
                msg = "Descarregando mesmo na tomada: o consumo atual do notebook está acima da potência do carregador.";
            else if (s.BatteryCharging)
                msg = $"Carregando até o limite de {limit}%.";
            else if (pct >= limit && limit < 100)
                msg = $"Carga pausada: nível atual ({pct}%) no limite de {limit}%.";
            else if (pct > limit)
                msg = $"Carga pausada: nível atual ({pct}%) acima do limite de {limit}%. Volta a carregar abaixo de {limit}%.";
        }
        ChargeReasonText.Text = msg ?? "";
        ChargeReasonText.Visibility = string.IsNullOrEmpty(msg) ? Visibility.Collapsed : Visibility.Visible;
    }
    private void CustomLimitSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (CustomLimitValueText is not null)
            CustomLimitValueText.Text = $"{(int)CustomLimitSlider.Value}%";
    }

    private void Limit80_Click(object sender, RoutedEventArgs e) => ApplyLimit(80, allowCustom: false);
    private void Limit100_Click(object sender, RoutedEventArgs e) => ApplyLimit(100, allowCustom: false);

    private void OneTime100_Click(object sender, RoutedEventArgs e)
    {
        if (!AppState.Instance.IsExclusiveModeActive)
        {
            StatusText.Text = "Ative o Controle Completo na tela Início antes de alterar o limite da bateria.";
            return;
        }
        var res = AppState.Instance.AtkAcpi.SetBatteryLimit(100, allowCustom: false, AsusServicesManager.IsAdministrator());
        if (res.Success)
        {
            AppState.Instance.Config.Update(c => c.OneTimeFullChargeUntilUtc = DateTime.UtcNow.AddHours(24));
            ApplyTechText();
        }
        StatusText.Text = res.Success ? "Carga 100% liberada por 24 horas (volta ao limite anterior depois)." : res.Message;
    }

    private void ApplyLimit(int pct, bool allowCustom)
    {
        if (!AppState.Instance.IsExclusiveModeActive)
        {
            StatusText.Text = "Modo Seguro ativo: ative o Controle Completo na tela Início para não conflitar com o MyASUS.";
            return;
        }
        var res = AppState.Instance.AtkAcpi.SetBatteryLimit(pct, allowCustom, AsusServicesManager.IsAdministrator());
        if (res.Success)
        {
            AppState.Instance.Config.Update(c =>
            {
                c.BatteryLimitPct = pct;
                c.OneTimeFullChargeUntilUtc = null;
            });
            ApplyTechText();
        }
        StatusText.Text = res.Message;
    }

    private void ReapplyBootToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = ReapplyBootToggle.IsChecked == true;
        AppState.Instance.Config.Update(c => c.StartupReapplyBatteryLimit = on);
        StatusText.Text = $"Reaplicação ao ligar {(on ? "ativada" : "desativada")}.";
    }

    private void HibernatePresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || AppState.Instance.ShowTechnicalDetails) return;
        if (HibernatePresetCombo.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out int mins))
        {
            HibernateMinutesBox.Text = mins.ToString();
            ApplyHibernateMinutes(mins);
        }
    }

    private void ApplyHibernate_Click(object sender, RoutedEventArgs e)
    {
        int mins = int.TryParse(HibernateMinutesBox.Text, out int m) ? Math.Clamp(m, 0, 1440) : 120;
        HibernateMinutesBox.Text = mins.ToString();
        ApplyHibernateMinutes(mins);
    }

    private void ApplyHibernateMinutes(int mins)
    {
        var res = AppState.Instance.WindowsPower.ApplyS0HibernateIdle(mins);
        if (res.Success)
            AppState.Instance.Config.Update(c => c.S0HibernateIdleMinutesDc = mins);
        StatusText.Text = res.Message;
    }

    private void Test60_Click(object sender, RoutedEventArgs e)
    {
        if (!AppState.Instance.IsExclusiveModeActive)
        {
            StatusText.Text = "Ative o Controle Completo na tela Início antes de testar o limite de 60%.";
            return;
        }
        var res = AppState.Instance.AtkAcpi.SetBatteryLimit(60, allowCustom: true, AsusServicesManager.IsAdministrator());
        StatusText.Text = res.Success
            ? "Teste de 60% enviado. Conecte o carregador e observe se o carregamento para em 60%."
            : res.Message;
    }

    private void Custom60Validated_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool ok = Custom60ValidatedCheck.IsChecked == true;
        CustomLimitPanel.IsEnabled = ok;
        AppState.Instance.Config.Update(c => c.Custom60Validated = ok);
    }

    private void ApplyCustomPct_Click(object sender, RoutedEventArgs e)
    {
        ApplyLimit((int)CustomLimitSlider.Value, allowCustom: true);
    }
}
