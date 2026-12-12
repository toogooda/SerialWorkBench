using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Hardware.Discovery;

/// <summary>
/// Fast, dependency-free Windows PnP serial port enumerator built on SetupAPI and CfgMgr32.
/// Retrieves COM port names along with VID/PID, parent USB device instance IDs (for composite
/// CDC serial numbers), hardware IDs, and physical USB LocationPaths.
/// </summary>
public sealed class WindowsSerialPortEnumerator : ISerialPortEnumerator
{
    private static readonly Guid GuidDevClassPorts = new("4D36E978-E325-11CE-BFC1-08002BE10318");
    private static readonly Guid GuidDevInterfaceComPort = new("86E0D1E0-8089-11D0-9CE4-08003E301F73");

    private static readonly DEVPROPKEY DevPKeyDeviceDesc = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 2);
    private static readonly DEVPROPKEY DevPKeyHardwareIds = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 3);
    private static readonly DEVPROPKEY DevPKeyManufacturer = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 13);
    private static readonly DEVPROPKEY DevPKeyFriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    private static readonly DEVPROPKEY DevPKeyLocationInfo = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 15);
    private static readonly DEVPROPKEY DevPKeyEnumeratorName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 24);
    private static readonly DEVPROPKEY DevPKeyLocationPaths = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 37);
    private static readonly DEVPROPKEY DevPKeyInstanceId = new(new Guid("78C34FC8-104A-4ACA-9EA4-524D52996E57"), 256);
    private static readonly DEVPROPKEY DevPKeyBusReportedDeviceDesc = new(new Guid("540B947E-8B40-45BC-A8A2-6A0B894CBDA2"), 4);

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const uint DicsFlagGlobal = 0x00000001;
    private const uint DiregDev = 0x00000001;
    private const uint KeyRead = 0x20019;
    private const uint CrSuccess = 0x00000000;
    private const uint CrBufferSmall = 0x0000001A;
    private const int ErrorInsufficientBuffer = 122;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    public IReadOnlyList<SerialDeviceInfo> EnumeratePorts()
    {
        var seenByInstanceId = new Dictionary<string, SerialDeviceInfo>(StringComparer.OrdinalIgnoreCase);

        // Query both COM port device interfaces and the Ports setup class to ensure full coverage
        // (USB-UART bridges, native USB CDC, FTDI VCP, Bluetooth SPP, virtual ports, onboard UARTs).
        EnumerateByGuid(GuidDevInterfaceComPort, DigcfPresent | DigcfDeviceInterface, seenByInstanceId);
        EnumerateByGuid(GuidDevClassPorts, DigcfPresent, seenByInstanceId);

        return seenByInstanceId.Values
            .OrderBy(d => ParseComPortNumber(d.PortName))
            .ThenBy(d => d.PortName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void EnumerateByGuid(
        Guid classOrInterfaceGuid,
        uint flags,
        Dictionary<string, SerialDeviceInfo> results)
    {
        var devInfoSet = SetupDiGetClassDevsW(in classOrInterfaceGuid, null, IntPtr.Zero, flags);
        if (devInfoSet == IntPtr.Zero || devInfoSet == InvalidHandleValue)
        {
            return;
        }

        try
        {
            var devInfoData = new SP_DEVINFO_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>()
            };

            for (uint index = 0; SetupDiEnumDeviceInfo(devInfoSet, index, ref devInfoData); index++)
            {
                var portName = ReadPortName(devInfoSet, in devInfoData);
                if (string.IsNullOrWhiteSpace(portName) ||
                    !portName.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var instanceId = GetDeviceStringProperty(devInfoSet, in devInfoData, DevPKeyInstanceId)
                    ?? GetDevInstId(devInfoData.DevInst)
                    ?? string.Empty;

                var dedupeKey = !string.IsNullOrEmpty(instanceId) ? instanceId : portName;
                if (results.ContainsKey(dedupeKey))
                {
                    continue;
                }

                var friendlyName = GetDeviceStringProperty(devInfoSet, in devInfoData, DevPKeyFriendlyName) ?? string.Empty;
                var description = GetDeviceStringProperty(devInfoSet, in devInfoData, DevPKeyDeviceDesc) ?? string.Empty;
                var manufacturer = GetDeviceStringProperty(devInfoSet, in devInfoData, DevPKeyManufacturer) ?? string.Empty;
                var enumerator = GetDeviceStringProperty(devInfoSet, in devInfoData, DevPKeyEnumeratorName) ?? string.Empty;
                var hardwareIds = GetDeviceStringListProperty(devInfoSet, in devInfoData, DevPKeyHardwareIds);
                var locationInfo = GetDeviceStringProperty(devInfoSet, in devInfoData, DevPKeyLocationInfo);
                var locationPaths = GetDeviceStringListProperty(devInfoSet, in devInfoData, DevPKeyLocationPaths);
                var busReportedDesc = GetDeviceStringProperty(devInfoSet, in devInfoData, DevPKeyBusReportedDeviceDesc);

                // Inspect parent USB devnode to capture composite parent serial number & fallback LocationPaths
                string? parentInstanceId = null;
                string? locationPath = locationPaths.FirstOrDefault();

                if (CM_Get_Parent(out var parentDevInst, devInfoData.DevInst, 0) == CrSuccess)
                {
                    parentInstanceId = GetDevInstId(parentDevInst);

                    if (string.IsNullOrWhiteSpace(locationPath))
                    {
                        var parentPaths = GetDevNodeStringListProperty(parentDevInst, DevPKeyLocationPaths);
                        locationPath = parentPaths.FirstOrDefault();
                    }

                    if (string.IsNullOrWhiteSpace(busReportedDesc))
                    {
                        busReportedDesc = GetDevNodeStringProperty(parentDevInst, DevPKeyBusReportedDeviceDesc);
                    }
                }

                results[dedupeKey] = new SerialDeviceInfo
                {
                    PortName = portName.Trim().ToUpperInvariant(),
                    FriendlyName = friendlyName,
                    Description = description,
                    Manufacturer = manufacturer,
                    Enumerator = enumerator,
                    InstanceId = instanceId,
                    ParentInstanceId = parentInstanceId,
                    HardwareIds = hardwareIds,
                    LocationPath = locationPath,
                    LocationInfo = locationInfo,
                    BusReportedDescription = busReportedDesc
                };
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfoSet);
        }
    }

    private static string? ReadPortName(IntPtr devInfoSet, in SP_DEVINFO_DATA devInfoData)
    {
        var hKey = SetupDiOpenDevRegKey(devInfoSet, in devInfoData, DicsFlagGlobal, 0, DiregDev, KeyRead);
        if (hKey == IntPtr.Zero || hKey == InvalidHandleValue)
        {
            return null;
        }

        using var safeHandle = new SafeRegistryHandle(hKey, ownsHandle: true);
        using var regKey = RegistryKey.FromHandle(safeHandle);
        return regKey.GetValue("PortName") as string;
    }

    private static string? GetDeviceStringProperty(
        IntPtr devInfoSet,
        in SP_DEVINFO_DATA devInfoData,
        DEVPROPKEY key)
    {
        var buffer = GetDevicePropertyBytes(devInfoSet, in devInfoData, key);
        return buffer is null ? null : DecodeNullTerminatedUtf16(buffer);
    }

    private static IReadOnlyList<string> GetDeviceStringListProperty(
        IntPtr devInfoSet,
        in SP_DEVINFO_DATA devInfoData,
        DEVPROPKEY key)
    {
        var buffer = GetDevicePropertyBytes(devInfoSet, in devInfoData, key);
        return buffer is null ? [] : DecodeMultiStringUtf16(buffer);
    }

    private static byte[]? GetDevicePropertyBytes(
        IntPtr devInfoSet,
        in SP_DEVINFO_DATA devInfoData,
        DEVPROPKEY key)
    {
        SetupDiGetDevicePropertyW(devInfoSet, in devInfoData, in key, out _, null, 0, out var requiredSize, 0);
        if (requiredSize == 0 || Marshal.GetLastWin32Error() != ErrorInsufficientBuffer)
        {
            return null;
        }

        var buffer = new byte[requiredSize];
        return SetupDiGetDevicePropertyW(devInfoSet, in devInfoData, in key, out _, buffer, requiredSize, out _, 0)
            ? buffer
            : null;
    }

    private static string? GetDevNodeStringProperty(uint devInst, DEVPROPKEY key)
    {
        var buffer = GetDevNodePropertyBytes(devInst, key);
        return buffer is null ? null : DecodeNullTerminatedUtf16(buffer);
    }

    private static IReadOnlyList<string> GetDevNodeStringListProperty(uint devInst, DEVPROPKEY key)
    {
        var buffer = GetDevNodePropertyBytes(devInst, key);
        return buffer is null ? [] : DecodeMultiStringUtf16(buffer);
    }

    private static byte[]? GetDevNodePropertyBytes(uint devInst, DEVPROPKEY key)
    {
        uint requiredSize = 0;
        var cr = CM_Get_DevNode_PropertyW(devInst, in key, out _, null, ref requiredSize, 0);
        if (cr != CrBufferSmall || requiredSize == 0)
        {
            return null;
        }

        var buffer = new byte[requiredSize];
        cr = CM_Get_DevNode_PropertyW(devInst, in key, out _, buffer, ref requiredSize, 0);
        return cr == CrSuccess ? buffer : null;
    }

    private static string? GetDevInstId(uint devInst)
    {
        if (CM_Get_Device_ID_Size(out var charLen, devInst, 0) != CrSuccess || charLen == 0)
        {
            return null;
        }

        var chars = new char[charLen + 1];
        var cr = CM_Get_Device_IDW(devInst, chars, (uint)chars.Length, 0);
        if (cr != CrSuccess)
        {
            return null;
        }

        var nullIdx = Array.IndexOf(chars, '\0');
        return nullIdx >= 0 ? new string(chars, 0, nullIdx) : new string(chars);
    }

    private static string DecodeNullTerminatedUtf16(byte[] buffer)
    {
        var str = Encoding.Unicode.GetString(buffer);
        var nullIdx = str.IndexOf('\0');
        return (nullIdx >= 0 ? str[..nullIdx] : str).Trim();
    }

    private static IReadOnlyList<string> DecodeMultiStringUtf16(byte[] buffer)
    {
        var raw = Encoding.Unicode.GetString(buffer);
        return raw.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static int ParseComPortNumber(string portName)
    {
        if (portName.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(portName.AsSpan(3), out var num))
        {
            return num;
        }

        return int.MaxValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DEVPROPKEY(Guid fmtid, uint pid)
    {
        public readonly Guid Fmtid = fmtid;
        public readonly uint Pid = pid;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        in Guid ClassGuid,
        string? Enumerator,
        IntPtr hwndParent,
        uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(
        IntPtr DeviceInfoSet,
        uint MemberIndex,
        ref SP_DEVINFO_DATA DeviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiOpenDevRegKey(
        IntPtr DeviceInfoSet,
        in SP_DEVINFO_DATA DeviceInfoData,
        uint Scope,
        uint HwProfile,
        uint KeyType,
        uint samDesired);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDevicePropertyW(
        IntPtr DeviceInfoSet,
        in SP_DEVINFO_DATA DeviceInfoData,
        in DEVPROPKEY PropertyKey,
        out uint PropertyType,
        byte[]? PropertyBuffer,
        uint PropertyBufferSize,
        out uint RequiredSize,
        uint Flags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Device_ID_Size(out uint pulLen, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_IDW(uint dnDevInst, [Out] char[] Buffer, uint BufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        in DEVPROPKEY PropertyKey,
        out uint PropertyType,
        byte[]? PropertyBuffer,
        ref uint PropertyBufferSize,
        uint ulFlags);
}
