namespace SerialWorkBench.Core.Models;

/// <summary>
/// Confidence tier used to identify a physical serial device across COM port renumbering.
/// </summary>
public enum IdentityTier
{
    /// <summary>
    /// Tier 1: Identified by USB VID + PID + unique hardware serial number (follows the device on any USB port).
    /// </summary>
    UniqueUsbSerial = 1,

    /// <summary>
    /// Tier 2: Identified by USB VID + PID + physical USB hub/port location path (follows the device on the same hub port).
    /// </summary>
    UsbLocationPath = 2,

    /// <summary>
    /// Tier 3: Fallback using device type (VID/PID / chip family / enumerator) when neither a unique serial nor a USB location path is available.
    /// </summary>
    DeviceTypeFallback = 3
}

/// <summary>
/// Resolved stable identity for a detected serial device.
/// </summary>
public sealed record DeviceIdentity
{
    public required string StableId { get; init; }
    public required IdentityTier Tier { get; init; }
    public string? Vid { get; init; }
    public string? Pid { get; init; }
    public string? UsbSerialNumber { get; init; }
    public string? InterfaceId { get; init; }
    public required string ChipFamily { get; init; }
    public required string Summary { get; init; }
}
