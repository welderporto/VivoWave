using System.Windows;
using Wpf.Ui.Controls;

namespace VivoWave.Views;

public partial class ExitRestoreAsusDialog : FluentWindow
{
    public ExitRestoreAsusDialog()
    {
        InitializeComponent();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
