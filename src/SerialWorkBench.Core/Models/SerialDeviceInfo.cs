namespace SerialWorkBench.Core.Models;

/// <summary>
/// Raw hardware and PnP metadata collected from Windows for a detected serial (COM) port.
/// </summary>
public sealed record SerialDeviceInfo
{
    public required string PortName { get; init; }
    public string FriendlyName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Manufacturer { get; init; } = string.Empty;
    public string Enumerator { get; init; } = string.Empty;
    public string InstanceId { get; init; } = string.Empty;
    public string? ParentInstanceId { get; init; }
    public IReadOnlyList<string> HardwareIds { get; init; } = [];
    public string? LocationPath { get; init; }
    public string? LocationInfo { get; init; }
    public string? BusReportedDescription { get; init; }
}
