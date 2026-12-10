using System.Windows;
using Wpf.Ui.Controls;

namespace VivoWave.Views;

public enum ExclusiveModeChoice
{
    Cancel,
    Always,
    ThisSessionOnly
}

public partial class ExclusiveModeDialog : FluentWindow
{
    public ExclusiveModeChoice SelectedChoice { get; private set; } = ExclusiveModeChoice.Cancel;

    public ExclusiveModeDialog()
    {
        InitializeComponent();
    }

    private void Always_Click(object sender, RoutedEventArgs e)
    {
        SelectedChoice = ExclusiveModeChoice.Always;
        DialogResult = true;
        Close();
    }

    private void ThisSession_Click(object sender, RoutedEventArgs e)
    {
        SelectedChoice = ExclusiveModeChoice.ThisSessionOnly;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        SelectedChoice = ExclusiveModeChoice.Cancel;
        DialogResult = false;
        Close();
    }
}
