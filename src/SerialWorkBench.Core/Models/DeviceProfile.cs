namespace SerialWorkBench.Core.Models;

/// <summary>
/// Persisted user configuration for a physical serial device, keyed by its resolved StableId.
/// </summary>
public sealed record DeviceProfile
{
    public required string StableId { get; init; }
    public required string DisplayName { get; init; }
    public required string ColorHex { get; init; }
    public SerialPortSettings Settings { get; init; } = new();
    public bool IsEnabled { get; init; } = false;
    public IdentityTier IdentityTier { get; init; } = IdentityTier.DeviceTypeFallback;
    public string ChipFamily { get; init; } = string.Empty;
    public string? Vid { get; init; }
    public string? Pid { get; init; }
    public string? LastKnownPortName { get; init; }
    public DateTimeOffset LastSeenUtc { get; init; } = DateTimeOffset.UtcNow;
}
