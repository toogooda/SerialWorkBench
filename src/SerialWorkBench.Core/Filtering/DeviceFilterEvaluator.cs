using System.Text.RegularExpressions;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Core.Filtering;

/// <summary>
/// Evaluates whether a detected COM device should be shown or hidden in the main sidebar.
/// Precedence:
/// 1. Per-device override (AlwaysShow / AlwaysHide by StableId)
/// 2. First matching enabled Include rule
/// 3. First matching enabled Exclude rule
/// 4. Visible by default
/// </summary>
public static class DeviceFilterEvaluator
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public static DeviceFilterDecision Evaluate(
        SerialDeviceInfo device,
        DeviceIdentity identity,
        DeviceFilterConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(config);

        if (config.DeviceOverrides.TryGetValue(identity.StableId, out var overrideMode))
        {
            if (overrideMode == DeviceOverrideMode.AlwaysShow)
            {
                return new DeviceFilterDecision
                {
                    IsVisible = true,
                    Reason = "Override: Always Show",
                    OverrideMode = DeviceOverrideMode.AlwaysShow
                };
            }

            if (overrideMode == DeviceOverrideMode.AlwaysHide)
            {
                return new DeviceFilterDecision
                {
                    IsVisible = false,
                    Reason = "Override: Always Hide",
                    OverrideMode = DeviceOverrideMode.AlwaysHide
                };
            }
        }

        // Enabled Include rules take precedence over Exclude rules
        foreach (var rule in config.Rules)
        {
            if (!rule.IsEnabled || rule.Action != FilterAction.Include)
            {
                continue;
            }

            if (MatchesRule(device, identity, rule))
            {
                return new DeviceFilterDecision
                {
                    IsVisible = true,
                    Reason = $"Shown by rule: {rule.Name}",
                    MatchedRuleId = rule.Id,
                    MatchedRuleName = rule.Name,
                    OverrideMode = DeviceOverrideMode.Auto
                };
            }
        }

        // Enabled Exclude rules hide matching clutter devices
        foreach (var rule in config.Rules)
        {
            if (!rule.IsEnabled || rule.Action != FilterAction.Exclude)
            {
                continue;
            }

            if (MatchesRule(device, identity, rule))
            {
                return new DeviceFilterDecision
                {
                    IsVisible = false,
                    Reason = $"Hidden by rule: {rule.Name}",
                    MatchedRuleId = rule.Id,
                    MatchedRuleName = rule.Name,
                    OverrideMode = DeviceOverrideMode.Auto
                };
            }
        }

        return new DeviceFilterDecision
        {
            IsVisible = true,
            Reason = "Visible (no filter matched)",
            OverrideMode = DeviceOverrideMode.Auto
        };
    }

    public static bool IsValidPattern(string? pattern, bool useRegex)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        if (!useRegex)
        {
            return true;
        }

        try
        {
            _ = new Regex(pattern, RegexOptions.IgnoreCase, RegexTimeout);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool MatchesRule(SerialDeviceInfo device, DeviceIdentity identity, DeviceFilterRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Pattern))
        {
            return false;
        }

        var candidates = GetFieldCandidates(device, identity, rule.Field);
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            if (MatchesText(candidate, rule.Pattern, rule.UseRegex))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string?> GetFieldCandidates(
        SerialDeviceInfo device,
        DeviceIdentity identity,
        FilterField field) => field switch
    {
        FilterField.DescriptionOrName =>
        [
            device.FriendlyName,
            device.Description,
            device.BusReportedDescription,
            identity.ChipFamily
        ],
        FilterField.BusReportedDescription => [device.BusReportedDescription],
        FilterField.Enumerator => [device.Enumerator],
        FilterField.Manufacturer => [device.Manufacturer],
        FilterField.VidPid =>
            identity.Vid is not null && identity.Pid is not null
                ? [$"{identity.Vid}:{identity.Pid}", $"VID_{identity.Vid}&PID_{identity.Pid}"]
                : [],
        FilterField.InstanceId => [device.InstanceId, device.ParentInstanceId],
        _ => []
    };

    private static bool MatchesText(string text, string pattern, bool useRegex)
    {
        if (!useRegex)
        {
            return text.Contains(pattern.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        try
        {
            return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase, RegexTimeout);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
