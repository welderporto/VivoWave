using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VivoWave.Services;
using Wpf.Ui.Controls;

namespace VivoWave.Views;

public partial class OnboardingWindow : FluentWindow
{
    private int _step = 1;
    private readonly bool _persistOnFinish;

    public OnboardingWindow() : this(persistOnFinish: true)
    {
    }

    public OnboardingWindow(bool persistOnFinish)
    {
        _persistOnFinish = persistOnFinish;
        InitializeComponent();

        var cfg = AppState.Instance.Config.Current;
        RadioSafeMode.IsChecked = !cfg.ExclusiveModeEnabled;
        RadioExclusiveMode.IsChecked = cfg.ExclusiveModeEnabled;
        IntroMinimizeTrayCheck.IsChecked = cfg.MinimizeToTrayOnClose;
        IntroShowTechCheck.IsChecked = cfg.ShowTechnicalDetails;

        UpdateStepUi();
    }

    private void UpdateStepUi()
    {
        StepPanel1.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        StepPanel2.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        StepPanel3.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        StepPanel4.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;

        SetPillState(StepPill1, StepPillText1, _step == 1);
        SetPillState(StepPill2, StepPillText2, _step == 2);
        SetPillState(StepPill3, StepPillText3, _step == 3);
        SetPillState(StepPill4, StepPillText4, _step == 4);

        BackButton.IsEnabled = _step > 1;
        NextButton.Content = _step == 4 ? "Começar a usar" : "Próximo";

        if (_step == 4)
        {
            string modeDesc = RadioExclusiveMode.IsChecked == true
                ? "Controle Completo: ao concluir, você escolherá entre ativar Sempre (ao ligar o PC) ou Apenas esta vez."
                : "Modo Seguro. O MyASUS continua ativo.";
            string presetDesc = (InitialPresetCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Manter atual";
            string techDesc = IntroShowTechCheck.IsChecked == true
                ? "Detalhes técnicos visíveis."
                : "Detalhes técnicos ocultos.";

            SummaryText.Text = $"{modeDesc}\n\nPerfil inicial: {presetDesc}.\n{techDesc}";
        }
    }

    private static void SetPillState(Border pill, System.Windows.Controls.TextBlock text, bool active)
    {
        pill.Background = active
            ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(45, 0, 120, 212))
            : System.Windows.Media.Brushes.Transparent;
        text.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        text.Opacity = active ? 1.0 : 0.7;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_step > 1)
        {
            _step--;
            UpdateStepUi();
        }
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_step < 4)
        {
            _step++;
            UpdateStepUi();
            return;
        }

        FinishOnboarding(applySelectedPreset: true);
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        FinishOnboarding(applySelectedPreset: false);
    }

    private void FinishOnboarding(bool applySelectedPreset)
    {
        if (_persistOnFinish)
        {
            bool minimizeTray = IntroMinimizeTrayCheck.IsChecked == true;
            bool showTech = IntroShowTechCheck.IsChecked == true;

            AppState.Instance.Config.Update(c =>
            {
                c.OnboardingCompleted = true;
                c.MinimizeToTrayOnClose = minimizeTray;
            });
            AppState.Instance.SetShowTechnicalDetails(showTech, persist: true);

            if (applySelectedPreset)
            {
                string tag = (InitialPresetCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Keep";
                if (!string.Equals(tag, "Keep", StringComparison.OrdinalIgnoreCase))
                {
                    AppState.Instance.ApuTuning.ApplyPreset(tag);
                }

                if (RadioExclusiveMode.IsChecked == true && !AppState.Instance.IsExclusiveModeActive)
                {
                    var dlg = new ExclusiveModeDialog { Owner = this };
                    dlg.ShowDialog();
                    if (dlg.SelectedChoice != ExclusiveModeChoice.Cancel)
                    {
                        bool always = dlg.SelectedChoice == ExclusiveModeChoice.Always;
                        if (AsusServicesManager.IsAdministrator())
                        {
                            AppState.Instance.ActivateExclusiveMode(always);
                        }
                        else
                        {
                            DialogResult = true;
                            Close();
                            AppState.Instance.RequestElevationAndExit(always ? "pause-asus-always" : "pause-asus-once", "Home");
                            return;
                        }
                    }
                }
            }
        }

        DialogResult = true;
        Close();
    }
}
