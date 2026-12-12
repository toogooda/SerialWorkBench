using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialWorkBench.Core.Filtering;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.App.ViewModels;

public sealed partial class DetectedDeviceFilterRowViewModel : ObservableObject
{
    private readonly Action<string, DeviceOverrideMode> _onOverrideChanged;
    private readonly Action<DetectedDeviceFilterRowViewModel> _onCreateHideRule;
    private bool _suppressNotification;

    public SerialDeviceInfo DeviceInfo { get; }
    public DeviceIdentity Identity { get; }
    public string StableId => Identity.StableId;
    public string PortName => DeviceInfo.PortName;
    public string FriendlyName => string.IsNullOrWhiteSpace(DeviceInfo.FriendlyName) ? DeviceInfo.PortName : DeviceInfo.FriendlyName;
    public string VidPidDisplay => Identity.Vid is not null && Identity.Pid is not null ? $"{Identity.Vid}:{Identity.Pid}" : "—";
    public string MetadataLine =>
        $"{Identity.ChipFamily} • VID:PID {VidPidDisplay} • {DeviceInfo.Enumerator}" +
        (!string.IsNullOrWhiteSpace(DeviceInfo.BusReportedDescription) ? $" • {DeviceInfo.BusReportedDescription}" : string.Empty);

    public IReadOnlyList<DeviceOverrideMode> OverrideModes { get; } = Enum.GetValues<DeviceOverrideMode>();

    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private string _statusText = "SHOWN";

    [ObservableProperty]
    private string _reason = string.Empty;

    [ObservableProperty]
    private DeviceOverrideMode _overrideMode;

    public string QuickHideTooltip => Identity.Vid is not null && Identity.Pid is not null
        ? $"Add a custom Hide rule matching VID:PID {Identity.Vid}:{Identity.Pid}"
        : $"Add a custom Hide rule matching '{FriendlyName}'";

    public DetectedDeviceFilterRowViewModel(
        SerialDeviceInfo deviceInfo,
        DeviceIdentity identity,
        DeviceFilterDecision decision,
        Action<string, DeviceOverrideMode> onOverrideChanged,
        Action<DetectedDeviceFilterRowViewModel> onCreateHideRule)
    {
        DeviceInfo = deviceInfo;
        Identity = identity;
        _onOverrideChanged = onOverrideChanged;
        _onCreateHideRule = onCreateHideRule;

        ApplyDecision(decision);
    }

    public void ApplyDecision(DeviceFilterDecision decision)
    {
        _suppressNotification = true;
        IsVisible = decision.IsVisible;
        StatusText = decision.IsVisible ? "SHOWN" : "HIDDEN";
        Reason = decision.Reason;
        OverrideMode = decision.OverrideMode;
        _suppressNotification = false;
    }

    [RelayCommand]
    private void CreateHideRule() => _onCreateHideRule(this);

    partial void OnOverrideModeChanged(DeviceOverrideMode value)
    {
        if (!_suppressNotification)
        {
            _onOverrideChanged(StableId, value);
        }
    }
}

public sealed partial class FilterRuleItemViewModel : ObservableObject
{
    private readonly Action<FilterRuleItemViewModel> _onToggled;
    private readonly Action<FilterRuleItemViewModel> _onDelete;
    private bool _suppressNotification;

    public string Id { get; }
    public string Name { get; }
    public bool IsBuiltIn { get; }
    public bool CanDelete => !IsBuiltIn;
    public FilterAction Action { get; }
    public FilterField Field { get; }
    public string Pattern { get; }
    public bool UseRegex { get; }

    public string ActionBadge => Action == FilterAction.Exclude ? "HIDE" : "SHOW";
    public bool IsExclude => Action == FilterAction.Exclude;
    public string FieldDisplay => Field switch
    {
        FilterField.DescriptionOrName => "Name / Desc",
        FilterField.BusReportedDescription => "Bus Desc",
        FilterField.Enumerator => "Enumerator",
        FilterField.Manufacturer => "Manufacturer",
        FilterField.VidPid => "VID:PID",
        FilterField.InstanceId => "Instance ID",
        _ => Field.ToString()
    };
    public string PatternSummary => UseRegex ? $"/{Pattern}/ (Regex)" : $"\"{Pattern}\"";

    [ObservableProperty]
    private bool _isEnabled;

    public FilterRuleItemViewModel(
        DeviceFilterRule rule,
        Action<FilterRuleItemViewModel> onToggled,
        Action<FilterRuleItemViewModel> onDelete)
    {
        Id = rule.Id;
        Name = rule.Name;
        IsBuiltIn = rule.IsBuiltIn;
        Action = rule.Action;
        Field = rule.Field;
        Pattern = rule.Pattern;
        UseRegex = rule.UseRegex;
        _onToggled = onToggled;
        _onDelete = onDelete;

        _suppressNotification = true;
        _isEnabled = rule.IsEnabled;
        _suppressNotification = false;
    }

    public DeviceFilterRule ToModel() => new()
    {
        Id = Id,
        Name = Name,
        IsEnabled = IsEnabled,
        IsBuiltIn = IsBuiltIn,
        Action = Action,
        Field = Field,
        Pattern = Pattern,
        UseRegex = UseRegex
    };

    [RelayCommand]
    private void Delete() => _onDelete(this);

    partial void OnIsEnabledChanged(bool value)
    {
        if (!_suppressNotification)
        {
            _onToggled(this);
        }
    }
}

public sealed partial class FilterSettingsViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _mainViewModel;
    private bool _disposed;

    public ObservableCollection<DetectedDeviceFilterRowViewModel> Devices { get; } = [];
    public ObservableCollection<FilterRuleItemViewModel> Rules { get; } = [];

    public IReadOnlyList<FilterAction> ActionOptions { get; } = Enum.GetValues<FilterAction>();
    public IReadOnlyList<FilterField> FieldOptions { get; } = Enum.GetValues<FilterField>();

    [ObservableProperty]
    private string _newRuleName = string.Empty;

    [ObservableProperty]
    private FilterAction _newRuleAction = FilterAction.Exclude;

    [ObservableProperty]
    private FilterField _newRuleField = FilterField.DescriptionOrName;

    [ObservableProperty]
    private string _newRulePattern = string.Empty;

    [ObservableProperty]
    private bool _newRuleUseRegex;

    [ObservableProperty]
    private string? _validationError;

    public int ShownCount => Devices.Count(d => d.IsVisible);
    public int HiddenCount => Devices.Count(d => !d.IsVisible);
    public bool HasNoDevices => Devices.Count == 0;
    public string FilterStorePath => _mainViewModel.FilterStorePath;

    public FilterSettingsViewModel(MainViewModel mainViewModel)
    {
        _mainViewModel = mainViewModel;
        _mainViewModel.DetectedDevicesChanged += OnMainDevicesChanged;

        RebuildRules();
        RebuildDeviceRows();
    }

    [RelayCommand]
    private void RefreshDevices()
    {
        _mainViewModel.RefreshPorts();
    }

    [RelayCommand]
    private void AddCustomRule()
    {
        ValidationError = null;
        var pattern = NewRulePattern?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            ValidationError = "Enter a pattern to match (e.g. 1915:C00A, PPK2, or Bluetooth).";
            return;
        }

        if (!DeviceFilterEvaluator.IsValidPattern(pattern, NewRuleUseRegex))
        {
            ValidationError = "Invalid regular expression syntax.";
            return;
        }

        var ruleName = string.IsNullOrWhiteSpace(NewRuleName)
            ? $"{(NewRuleAction == FilterAction.Exclude ? "Hide" : "Show")} {pattern}"
            : NewRuleName.Trim();

        var rule = new DeviceFilterRule
        {
            Id = "custom-" + Guid.NewGuid().ToString("N")[..8],
            Name = ruleName,
            IsEnabled = true,
            IsBuiltIn = false,
            Action = NewRuleAction,
            Field = NewRuleField,
            Pattern = pattern,
            UseRegex = NewRuleUseRegex
        };

        _mainViewModel.FilterConfiguration.Rules.Add(rule);
        NewRuleName = string.Empty;
        NewRulePattern = string.Empty;
        NewRuleUseRegex = false;

        RebuildRules();
        _mainViewModel.NotifyFilterConfigurationChanged();
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        ValidationError = null;
        _mainViewModel.NotifyFilterConfigurationChanged(resetToDefaults: true);
        RebuildRules();
        RebuildDeviceRows();
    }

    private void OnMainDevicesChanged(object? sender, EventArgs e)
    {
        RebuildDeviceRows();
    }

    private void OnDeviceOverrideChanged(string stableId, DeviceOverrideMode mode)
    {
        if (mode == DeviceOverrideMode.Auto)
        {
            _mainViewModel.FilterConfiguration.DeviceOverrides.Remove(stableId);
        }
        else
        {
            _mainViewModel.FilterConfiguration.DeviceOverrides[stableId] = mode;
        }

        _mainViewModel.NotifyFilterConfigurationChanged();
    }

    private void OnCreateHideRuleFromDevice(DetectedDeviceFilterRowViewModel row)
    {
        ValidationError = null;

        FilterField field;
        string pattern;
        string name;

        if (row.Identity.Vid is not null && row.Identity.Pid is not null)
        {
            field = FilterField.VidPid;
            pattern = $"{row.Identity.Vid}:{row.Identity.Pid}";
            name = $"Hide {row.Identity.ChipFamily} ({pattern})";
        }
        else
        {
            field = FilterField.DescriptionOrName;
            pattern = !string.IsNullOrWhiteSpace(row.DeviceInfo.Description)
                ? row.DeviceInfo.Description
                : row.FriendlyName;
            name = $"Hide {pattern}";
        }

        // Avoid adding an identical duplicate custom rule
        var alreadyExists = _mainViewModel.FilterConfiguration.Rules.Any(r =>
            r.Action == FilterAction.Exclude &&
            r.Field == field &&
            string.Equals(r.Pattern, pattern, StringComparison.OrdinalIgnoreCase));

        if (!alreadyExists)
        {
            _mainViewModel.FilterConfiguration.Rules.Add(new DeviceFilterRule
            {
                Id = "custom-" + Guid.NewGuid().ToString("N")[..8],
                Name = name,
                IsEnabled = true,
                IsBuiltIn = false,
                Action = FilterAction.Exclude,
                Field = field,
                Pattern = pattern,
                UseRegex = false
            });
        }

        // Clear any AlwaysShow override on this device so the new hide rule takes effect immediately
        _mainViewModel.FilterConfiguration.DeviceOverrides.Remove(row.StableId);

        RebuildRules();
        _mainViewModel.NotifyFilterConfigurationChanged();
    }

    private void OnRuleToggled(FilterRuleItemViewModel ruleVm)
    {
        var list = _mainViewModel.FilterConfiguration.Rules;
        var index = list.FindIndex(r => r.Id == ruleVm.Id);
        if (index >= 0)
        {
            list[index] = ruleVm.ToModel();
            _mainViewModel.NotifyFilterConfigurationChanged();
        }
    }

    private void OnDeleteRule(FilterRuleItemViewModel ruleVm)
    {
        if (ruleVm.IsBuiltIn)
        {
            return;
        }

        _mainViewModel.FilterConfiguration.Rules.RemoveAll(r => r.Id == ruleVm.Id);
        RebuildRules();
        _mainViewModel.NotifyFilterConfigurationChanged();
    }

    private void RebuildRules()
    {
        Rules.Clear();
        foreach (var rule in _mainViewModel.FilterConfiguration.Rules)
        {
            Rules.Add(new FilterRuleItemViewModel(rule, OnRuleToggled, OnDeleteRule));
        }
    }

    private void RebuildDeviceRows()
    {
        Devices.Clear();
        foreach (var entry in _mainViewModel.AllDetectedDevices)
        {
            var decision = DeviceFilterEvaluator.Evaluate(
                entry.DeviceInfo,
                entry.Identity,
                _mainViewModel.FilterConfiguration);

            Devices.Add(new DetectedDeviceFilterRowViewModel(
                entry.DeviceInfo,
                entry.Identity,
                decision,
                OnDeviceOverrideChanged,
                OnCreateHideRuleFromDevice));
        }

        OnPropertyChanged(nameof(ShownCount));
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(HasNoDevices));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _mainViewModel.DetectedDevicesChanged -= OnMainDevicesChanged;
    }
}
