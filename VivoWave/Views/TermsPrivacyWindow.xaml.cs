using System.Windows;
using VivoWave.Services;
using Wpf.Ui.Controls;

namespace VivoWave.Views;

public partial class TermsPrivacyWindow : FluentWindow
{
    private readonly bool _reviewOnly;
    private readonly bool _persistOnAccept;

    public TermsPrivacyWindow() : this(reviewOnly: false, persistOnAccept: true)
    {
    }

    public TermsPrivacyWindow(bool reviewOnly, bool persistOnAccept = true)
    {
        _reviewOnly = reviewOnly;
        _persistOnAccept = persistOnAccept;
        InitializeComponent();

        TermsVersionSubtitle.Text = $"Versão {SupabaseTelemetryService.CurrentTermsVersion} · Transparência e segurança no uso do VivoWave";

        if (reviewOnly)
        {
            ConsentCard.Visibility = Visibility.Collapsed;
            DeclineButton.Visibility = Visibility.Collapsed;
            AcceptButton.Visibility = Visibility.Collapsed;
            CloseOnlyButton.Visibility = Visibility.Visible;
        }
        else
        {
            AllowDiagnosticsCheck.IsChecked = AppState.Instance.Config.Current.CloudDiagnosticsEnabled;
            AcceptButton.IsEnabled = AcceptTermsCheck.IsChecked == true;
        }
    }

    private void AcceptTermsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_reviewOnly && AcceptButton is not null)
            AcceptButton.IsEnabled = AcceptTermsCheck.IsChecked == true;
    }

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (_persistOnAccept)
        {
            bool diagEnabled = AllowDiagnosticsCheck.IsChecked == true;
            if (string.IsNullOrWhiteSpace(AppState.Instance.Config.Current.AnonymousInstallationId))
                AppState.Instance.SupabaseTelemetry.GetOrCreateInstallationId();

            AppState.Instance.Config.Update(c =>
            {
                c.TermsAccepted = true;
                c.TermsAcceptedVersion = SupabaseTelemetryService.CurrentTermsVersion;
                c.TermsAcceptedAtUtc = DateTime.UtcNow;
                c.CloudDiagnosticsEnabled = diagEnabled;
            });

            if (diagEnabled)
            {
                _ = AppState.Instance.SupabaseTelemetry.SendEventAsync("terms_accepted", new Dictionary<string, object?>
                {
                    ["admin"] = AsusServicesManager.IsAdministrator()
                });
            }
        }

        DialogResult = true;
        Close();
    }

    private void Decline_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void CloseOnly_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
