using System.Text.RegularExpressions;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Core.Identity;

/// <summary>
/// Matches live detected hardware to saved <see cref="DeviceProfile"/> records across COM port
/// renumbering and suggests compatible offline profiles when a no-serial adapter (e.g. CH340)
/// is moved to a different USB port.
/// </summary>
public static partial class DeviceProfileMatcher
{
    public static DeviceProfile? FindExactMatch(
        DeviceIdentity identity,
        IReadOnlyDictionary<string, DeviceProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(profiles);

        return profiles.TryGetValue(identity.StableId, out var match) ? match : null;
    }

    /// <summary>
    /// Returns offline saved profiles whose hardware type (VID:PID or chip family) matches the target device,
    /// ordered by most recently seen.
    /// </summary>
    public static IReadOnlyList<DeviceProfile> FindCompatibleOfflineProfiles(
        DeviceIdentity targetIdentity,
        IReadOnlyDictionary<string, DeviceProfile> allProfiles,
        IReadOnlySet<string> currentlyOnlineIds)
    {
        ArgumentNullException.ThrowIfNull(targetIdentity);
        ArgumentNullException.ThrowIfNull(allProfiles);
        ArgumentNullException.ThrowIfNull(currentlyOnlineIds);

        var matches = new List<DeviceProfile>();

        foreach (var profile in allProfiles.Values)
        {
            if (profile.StableId.Equals(targetIdentity.StableId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (currentlyOnlineIds.Contains(profile.StableId))
            {
                continue;
            }

            if (IsHardwareCompatible(targetIdentity, profile))
            {
                matches.Add(profile);
            }
        }

        return matches
            .OrderByDescending(p => p.LastSeenUtc)
            .ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Migrates an offline profile's user settings (name, color, UART settings, enabled state)
    /// onto a live device's <see cref="DeviceIdentity.StableId"/>.
    /// </summary>
    public static DeviceProfile AdoptProfile(
        DeviceProfile sourceOfflineProfile,
        SerialDeviceInfo targetDevice,
        DeviceIdentity targetIdentity)
    {
        ArgumentNullException.ThrowIfNull(sourceOfflineProfile);
        ArgumentNullException.ThrowIfNull(targetDevice);
        ArgumentNullException.ThrowIfNull(targetIdentity);

        return sourceOfflineProfile with
        {
            StableId = targetIdentity.StableId,
            IdentityTier = targetIdentity.Tier,
            ChipFamily = targetIdentity.ChipFamily,
            Vid = targetIdentity.Vid,
            Pid = targetIdentity.Pid,
            LastKnownPortName = targetDevice.PortName,
            LastSeenUtc = DateTimeOffset.UtcNow
        };
    }

    private static bool IsHardwareCompatible(DeviceIdentity targetIdentity, DeviceProfile candidate)
    {
        var (candVid, candPid) = GetProfileVidPid(candidate);

        if (!string.IsNullOrEmpty(targetIdentity.Vid) &&
            !string.IsNullOrEmpty(targetIdentity.Pid) &&
            !string.IsNullOrEmpty(candVid) &&
            !string.IsNullOrEmpty(candPid))
        {
            return targetIdentity.Vid.Equals(candVid, StringComparison.OrdinalIgnoreCase) &&
                   targetIdentity.Pid.Equals(candPid, StringComparison.OrdinalIgnoreCase);
        }

        return !string.IsNullOrWhiteSpace(targetIdentity.ChipFamily) &&
               !targetIdentity.ChipFamily.Equals("Serial Device", StringComparison.OrdinalIgnoreCase) &&
               targetIdentity.ChipFamily.Equals(candidate.ChipFamily, StringComparison.OrdinalIgnoreCase);
    }

    private static (string? Vid, string? Pid) GetProfileVidPid(DeviceProfile profile)
    {
        if (!string.IsNullOrEmpty(profile.Vid) && !string.IsNullOrEmpty(profile.Pid))
        {
            return (profile.Vid, profile.Pid);
        }

        // Backwards compatibility for profiles saved prior to Vid/Pid fields: parse from StableId
        var match = StableIdVidPidRegex().Match(profile.StableId);
        return match.Success
            ? (match.Groups["vid"].Value.ToUpperInvariant(), match.Groups["pid"].Value.ToUpperInvariant())
            : (null, null);
    }

    [GeneratedRegex(@"^(?:usb-serial|usb-loc|dev-type):(?<vid>[0-9A-Fa-f]{4}):(?<pid>[0-9A-Fa-f]{4})(?::|$)")]
    private static partial Regex StableIdVidPidRegex();
}
