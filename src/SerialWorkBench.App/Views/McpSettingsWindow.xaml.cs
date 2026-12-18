using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using SerialWorkBench.App.ViewModels;
using Wpf.Ui.Controls;

namespace SerialWorkBench.App.Views;

public partial class McpSettingsWindow : FluentWindow
{
    private readonly McpSettingsViewModel _viewModel;

    public McpSettingsWindow(McpSettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    private void PortTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _viewModel.TryApplyPort();
            e.Handled = true;
        }
    }

    private void ApplyPortButton_Click(object sender, RoutedEventArgs e)
        => _viewModel.TryApplyPort();

    private void ResetPortButton_Click(object sender, RoutedEventArgs e)
        => _viewModel.ResetDefaultPort();

    private void CopySetupPromptButton_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_viewModel.SetupPrompt);
        _viewModel.SetFeedback("Copied AI setup prompt to clipboard.");
    }

    private void CopyEndpointUrlButton_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_viewModel.EndpointUrl);
        _viewModel.SetFeedback($"Copied {_viewModel.EndpointUrl} to clipboard.");
    }

    private void CopyConfigButton_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_viewModel.ConfigSnippet);
        _viewModel.SetFeedback($"Copied {_viewModel.SelectedConfigFormat.DisplayName} snippet.");
    }

    private void CopySkillButton_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_viewModel.SkillMarkdown);
        _viewModel.SetFeedback("Copied SKILL.md to clipboard.");
    }

    private void SaveSkillButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save SerialWorkBench AI Skill (SKILL.md)",
            FileName = "SKILL.md",
            Filter = "Markdown files (*.md)|*.md|All files (*.*)|*.*",
            DefaultExt = ".md"
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FileName))
        {
            File.WriteAllText(dialog.FileName, _viewModel.SkillMarkdown);
            _viewModel.SetFeedback($"Saved SKILL.md to {Path.GetFileName(dialog.FileName)}.");
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
        => Close();
}
