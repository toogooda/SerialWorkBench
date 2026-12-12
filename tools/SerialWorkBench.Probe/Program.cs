using SerialWorkBench.Core.Identity;
using SerialWorkBench.Hardware.Discovery;

var enumerator = new WindowsSerialPortEnumerator();
var devices = enumerator.EnumeratePorts();

Console.WriteLine("================================================================================");
Console.WriteLine($"SerialWorkBench Hardware ID Probe — Found {devices.Count} COM device(s)");
Console.WriteLine("================================================================================");

if (devices.Count == 0)
{
    Console.WriteLine("No COM ports detected on this machine.");
    return;
}

Console.WriteLine();
Console.WriteLine($"{"Port",-7} {"Tier",-6} {"VID:PID",-10} {"Chip Family",-28} {"Friendly Name"}");
Console.WriteLine(new string('-', 95));

foreach (var dev in devices)
{
    var id = DeviceIdentityResolver.Resolve(dev);
    var vidPid = id.Vid is not null && id.Pid is not null ? $"{id.Vid}:{id.Pid}" : "-";
    Console.WriteLine($"{dev.PortName,-7} T{(int)id.Tier,-5} {vidPid,-10} {Truncate(id.ChipFamily, 28),-28} {dev.FriendlyName}");
}

Console.WriteLine();
Console.WriteLine("--- Detailed PnP Diagnostics ---");

foreach (var dev in devices)
{
    var id = DeviceIdentityResolver.Resolve(dev);
    Console.WriteLine();
    Console.WriteLine($"[{dev.PortName}] {dev.FriendlyName}");
    Console.WriteLine($"  Description      : {dev.Description}");
    Console.WriteLine($"  BusReportedDesc  : {dev.BusReportedDescription ?? "(none)"}");
    Console.WriteLine($"  Manufacturer     : {dev.Manufacturer}");
    Console.WriteLine($"  Enumerator       : {dev.Enumerator}");
    Console.WriteLine($"  InstanceId       : {dev.InstanceId}");
    Console.WriteLine($"  ParentInstanceId : {dev.ParentInstanceId ?? "(none)"}");
    Console.WriteLine($"  LocationInfo     : {dev.LocationInfo ?? "(none)"}");
    Console.WriteLine($"  LocationPath     : {dev.LocationPath ?? "(none)"}");
    Console.WriteLine($"  HardwareIds      : {(dev.HardwareIds.Count > 0 ? string.Join(" | ", dev.HardwareIds) : "(none)")}");
    Console.WriteLine($"  --> IdentityTier : {id.Tier} ({id.Summary})");
    Console.WriteLine($"  --> StableId     : {id.StableId}");
}

static string Truncate(string value, int maxLen)
    => value.Length <= maxLen ? value : value[..(maxLen - 1)] + "…";
