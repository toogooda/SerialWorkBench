using System.Windows;
using SerialWorkBench.App.ViewModels;
using Wpf.Ui.Controls;

namespace SerialWorkBench.App.Views;

public partial class FilterSettingsWindow : FluentWindow
{
    private readonly FilterSettingsViewModel _viewModel;

    public FilterSettingsWindow(FilterSettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
        => Close();
}
