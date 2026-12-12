using System.Windows;
using SerialWorkBench.App.ViewModels;
using Wpf.Ui.Controls;

namespace SerialWorkBench.App.Views;

public partial class PortSettingsWindow : FluentWindow
{
    public PortSettingsViewModel ViewModel { get; }

    public PortSettingsWindow(PortSettingsViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
    }

    private void AdoptButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.TryMarkAdoptSelectedProfile())
        {
            DialogResult = true;
            Close();
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
