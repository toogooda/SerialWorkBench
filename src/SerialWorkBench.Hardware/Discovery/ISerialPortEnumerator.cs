using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Hardware.Discovery;

/// <summary>
/// Enumerates serial (COM) ports currently present on the system along with their hardware metadata.
/// </summary>
public interface ISerialPortEnumerator
{
    IReadOnlyList<SerialDeviceInfo> EnumeratePorts();
}
