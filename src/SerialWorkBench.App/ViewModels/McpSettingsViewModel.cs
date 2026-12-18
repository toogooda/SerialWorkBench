using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using SerialWorkBench.Core.Mcp;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.App.ViewModels;

public sealed record McpConfigFormatOption(McpAgentConfigFormat Format, string DisplayName);

public sealed partial class McpSettingsViewModel : ObservableObject
{
    private readonly MainViewModel _mainViewModel;
    private readonly string _bridgeExePath;

    public IReadOnlyList<McpConfigFormatOption> ConfigFormats { get; } =
    [
        new(McpAgentConfigFormat.GenericStdioJson, "Antigravity / Cursor / Generic stdio (Recommended)"),
        new(McpAgentConfigFormat.ClaudeCodeStdioCli, "Claude Code CLI (Recommended)"),
        new(McpAgentConfigFormat.VsCodeStdioJson, "VS Code Copilot (.vscode/mcp.json)"),
        new(McpAgentConfigFormat.DirectHttpJson, "Direct HTTP URL (Advanced)")
    ];

    [ObservableProperty]
    private string _portText;

    [ObservableProperty]
    private string? _validationError;

    [ObservableProperty]
    private string? _feedbackMessage;

    [ObservableProperty]
    private McpConfigFormatOption _selectedConfigFormat;

    public int ActivePort => _mainViewModel.McpPort;
    public bool IsListening => _mainViewModel.IsMcpListening;
    public string StatusBannerText => IsListening
        ? $"Listening locally at {EndpointUrl} ({(_mainViewModel.McpEnabled ? "AI access ON" : "AI access OFF / locked")})"
        : (_mainViewModel.McpBindError ?? $"Not listening on port {ActivePort}");

    public string EndpointUrl => McpSkillDocument.GetEndpointUrl(ActivePort);
    public string SkillUrl => McpSkillDocument.GetSkillUrl(ActivePort);
    public string SetupPrompt => McpSkillDocument.BuildSetupPrompt(ActivePort, _bridgeExePath);
    public string ConfigSnippet => McpSkillDocument.BuildAgentConfigSnippet(SelectedConfigFormat.Format, ActivePort, _bridgeExePath);
    public string SkillMarkdown => McpSkillDocument.BuildSkillMarkdown(ActivePort, _mainViewModel.AppVersion);

    public McpSettingsViewModel(MainViewModel mainViewModel)
    {
        _mainViewModel = mainViewModel;
        _bridgeExePath = ResolveBridgeExePath();
        _portText = mainViewModel.McpPort.ToString(CultureInfo.InvariantCulture);
        _selectedConfigFormat = ConfigFormats[0];
    }

    private static string ResolveBridgeExePath()
    {
        var current = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(current) &&
            current.EndsWith("SerialWorkBench.App.exe", StringComparison.OrdinalIgnoreCase))
        {
            return current;
        }

        var localCandidate = System.IO.Path.Combine(AppContext.BaseDirectory, "SerialWorkBench.App.exe");
        return System.IO.File.Exists(localCandidate)
            ? localCandidate
            : @"%LocalAppData%\Programs\SerialWorkBench\SerialWorkBench.App.exe";
    }

    partial void OnSelectedConfigFormatChanged(McpConfigFormatOption value)
    {
        OnPropertyChanged(nameof(ConfigSnippet));
    }

    public bool TryApplyPort()
    {
        ValidationError = null;
        FeedbackMessage = null;

        if (!int.TryParse(PortText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            parsed < AppSettings.MinMcpPort ||
            parsed > AppSettings.MaxMcpPort)
        {
            ValidationError = $"Please enter a valid port number between {AppSettings.MinMcpPort} and {AppSettings.MaxMcpPort}.";
            return false;
        }

        var bound = _mainViewModel.SetMcpPort(parsed);
        PortText = _mainViewModel.McpPort.ToString(CultureInfo.InvariantCulture);
        RefreshComputedProperties();

        if (bound)
        {
            FeedbackMessage = $"Bound MCP server to 127.0.0.1:{ActivePort}.";
        }
        else
        {
            ValidationError = _mainViewModel.McpBindError ?? $"Could not bind port {parsed}.";
        }

        return bound;
    }

    public void ResetDefaultPort()
    {
        PortText = AppSettings.DefaultMcpPort.ToString(CultureInfo.InvariantCulture);
        TryApplyPort();
    }

    public void SetFeedback(string message)
    {
        ValidationError = null;
        FeedbackMessage = message;
    }

    public void RefreshComputedProperties()
    {
        OnPropertyChanged(nameof(ActivePort));
        OnPropertyChanged(nameof(IsListening));
        OnPropertyChanged(nameof(StatusBannerText));
        OnPropertyChanged(nameof(EndpointUrl));
        OnPropertyChanged(nameof(SkillUrl));
        OnPropertyChanged(nameof(SetupPrompt));
        OnPropertyChanged(nameof(ConfigSnippet));
        OnPropertyChanged(nameof(SkillMarkdown));
    }
}
