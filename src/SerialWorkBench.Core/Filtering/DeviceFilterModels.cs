namespace SerialWorkBench.Core.Filtering;

public enum FilterAction
{
    Exclude = 0,
    Include = 1
}

public enum FilterField
{
    DescriptionOrName = 0,
    BusReportedDescription = 1,
    Enumerator = 2,
    Manufacturer = 3,
    VidPid = 4,
    InstanceId = 5
}

public enum DeviceOverrideMode
{
    Auto = 0,
    AlwaysShow = 1,
    AlwaysHide = 2
}

public sealed record DeviceFilterRule
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool IsEnabled { get; init; } = true;
    public bool IsBuiltIn { get; init; } = false;
    public FilterAction Action { get; init; } = FilterAction.Exclude;
    public FilterField Field { get; init; } = FilterField.DescriptionOrName;
    public required string Pattern { get; init; }
    public bool UseRegex { get; init; } = false;
}

public sealed record DeviceFilterDecision
{
    public required bool IsVisible { get; init; }
    public required string Reason { get; init; }
    public string? MatchedRuleId { get; init; }
    public string? MatchedRuleName { get; init; }
    public DeviceOverrideMode OverrideMode { get; init; } = DeviceOverrideMode.Auto;
}

public sealed class DeviceFilterConfiguration
{
    public List<DeviceFilterRule> Rules { get; set; } = [];
    public Dictionary<string, DeviceOverrideMode> DeviceOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static DeviceFilterConfiguration CreateDefault() => new()
    {
        Rules =
        [
            new DeviceFilterRule
            {
                Id = "builtin-bluetooth-enum",
                Name = "Bluetooth Serial (BTHENUM)",
                IsEnabled = true,
                IsBuiltIn = true,
                Action = FilterAction.Exclude,
                Field = FilterField.Enumerator,
                Pattern = "BTHENUM",
                UseRegex = false
            },
            new DeviceFilterRule
            {
                Id = "builtin-bluetooth-name",
                Name = "Bluetooth Serial Links",
                IsEnabled = true,
                IsBuiltIn = true,
                Action = FilterAction.Exclude,
                Field = FilterField.DescriptionOrName,
                Pattern = "Bluetooth",
                UseRegex = false
            },
            new DeviceFilterRule
            {
                Id = "builtin-intel-amt",
                Name = "Intel AMT / SOL",
                IsEnabled = true,
                IsBuiltIn = true,
                Action = FilterAction.Exclude,
                Field = FilterField.DescriptionOrName,
                Pattern = @"Active Management|Intel.*AMT|\bSOL\b",
                UseRegex = true
            },
            new DeviceFilterRule
            {
                Id = "builtin-modem",
                Name = "Dial-Up / Fax Modems",
                IsEnabled = true,
                IsBuiltIn = true,
                Action = FilterAction.Exclude,
                Field = FilterField.DescriptionOrName,
                Pattern = "Modem",
                UseRegex = false
            },
            new DeviceFilterRule
            {
                Id = "builtin-acpi-legacy",
                Name = "Motherboard Legacy COM (ACPI)",
                IsEnabled = true,
                IsBuiltIn = true,
                Action = FilterAction.Exclude,
                Field = FilterField.Enumerator,
                Pattern = "ACPI",
                UseRegex = false
            },
            new DeviceFilterRule
            {
                Id = "builtin-virtual-root",
                Name = "Virtual / Root-Enumerated Ports",
                IsEnabled = true,
                IsBuiltIn = true,
                Action = FilterAction.Exclude,
                Field = FilterField.Enumerator,
                Pattern = "ROOT",
                UseRegex = false
            }
        ],
        DeviceOverrides = new Dictionary<string, DeviceOverrideMode>(StringComparer.OrdinalIgnoreCase)
    };
}
