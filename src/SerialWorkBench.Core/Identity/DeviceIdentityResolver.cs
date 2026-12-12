using System.Text.RegularExpressions;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Core.Identity;

/// <summary>
/// Resolves a deterministic 3-tier hardware identity from Windows PnP metadata so device
/// aliases, colors, and settings persist even when Windows reassigns COM port numbers.
/// </summary>
public static partial class DeviceIdentityResolver
{
    private static readonly HashSet<string> DummySerialNumbers = new(StringComparer.OrdinalIgnoreCase)
    {
        "0",
        "00",
        "000",
        "0000",
        "0001",
        "00000",
        "000000",
        "00000000",
        "000000000000",
        "1234",
        "12345",
        "123456",
        "1234567",
        "12345678",
        "123456789",
        "1234567890",
        "ABCDEF",
        "NONE",
        "N/A",
        "SERIAL",
        "UNKNOWN",
        "DEFAULT"
    };

    private static readonly Dictionary<(string Vid, string Pid), string> KnownChipsByVidPid = new()
    {
        // WCH (WinChipHead)
        [("1A86", "7523")] = "WCH CH340",
        [("1A86", "7522")] = "WCH CH340K",
        [("1A86", "5523")] = "WCH CH341",
        [("1A86", "55D4")] = "WCH CH9102",
        [("1A86", "55D3")] = "WCH CH343",
        [("1A86", "55D5")] = "WCH CH344",
        [("1A86", "55D8")] = "WCH CH9101",

        // FTDI
        [("0403", "6001")] = "FTDI FT232R",
        [("0403", "6010")] = "FTDI FT2232",
        [("0403", "6011")] = "FTDI FT4232",
        [("0403", "6014")] = "FTDI FT232H",
        [("0403", "6015")] = "FTDI FT231X / FT230X",

        // Silicon Labs
        [("10C4", "EA60")] = "Silicon Labs CP210x",
        [("10C4", "EA70")] = "Silicon Labs CP2105 Dual",
        [("10C4", "EA71")] = "Silicon Labs CP2108 Quad",

        // Prolific
        [("067B", "2303")] = "Prolific PL2303",
        [("067B", "23A3")] = "Prolific PL2303G",
        [("067B", "23C3")] = "Prolific PL2303GC",

        // Espressif
        [("303A", "1001")] = "Espressif ESP32 USB-JTAG/Serial",
        [("303A", "0002")] = "Espressif ESP32-S2 CDC",
        [("303A", "0009")] = "Espressif ESP32-S3 CDC",

        // Raspberry Pi / RP2040 / RP2350
        [("2E8A", "000A")] = "Raspberry Pi Pico (RP2040)",
        [("2E8A", "0005")] = "Raspberry Pi Pico MicroPython",
        [("2E8A", "0009")] = "Raspberry Pi Pico SDK",
        [("2E8A", "000F")] = "Raspberry Pi Pico 2 (RP2350)",

        // Arduino
        [("2341", "0043")] = "Arduino Uno",
        [("2341", "0001")] = "Arduino Uno",
        [("2341", "0042")] = "Arduino Mega 2560",
        [("2341", "8036")] = "Arduino Leonardo",
        [("2341", "8037")] = "Arduino Micro",
        [("2341", "0058")] = "Arduino Nano Every",

        // STMicroelectronics
        [("0483", "5740")] = "STM32 Virtual COM Port",
        [("0483", "374B")] = "ST-LINK/V2-1 VCP",
        [("0483", "374E")] = "STLINK-V3 VCP",
        [("0483", "374F")] = "STLINK-V3 VCP",

        // PJRC Teensy
        [("16C0", "0483")] = "Teensy USB Serial",

        // Microchip / Atmel
        [("04D8", "000A")] = "Microchip MCP2200/CDC",
        [("04D8", "00DD")] = "Microchip MCP2221",
        [("03EB", "2111")] = "Atmel EDBG VCP",

        // Nordic Semiconductor
        [("1915", "520F")] = "Nordic nRF52 USB CDC",
        [("1366", "0105")] = "SEGGER J-Link CDC",
        [("1366", "1015")] = "SEGGER J-Link CDC",
        [("1366", "1051")] = "SEGGER J-Link CDC"
    };

    private static readonly Dictionary<string, string> KnownVendorsByVid = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1A86"] = "WCH USB-Serial",
        ["0403"] = "FTDI USB-Serial",
        ["10C4"] = "Silicon Labs CP210x",
        ["067B"] = "Prolific PL2303",
        ["303A"] = "Espressif ESP32",
        ["2E8A"] = "Raspberry Pi USB-Serial",
        ["2341"] = "Arduino",
        ["0483"] = "STMicroelectronics",
        ["16C0"] = "Teensy / V-USB",
        ["1366"] = "SEGGER J-Link",
        ["239A"] = "Adafruit",
        ["1B4F"] = "SparkFun",
        ["0D28"] = "ARM mbed / DAPLink"
    };

    public static DeviceIdentity Resolve(SerialDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);

        var (vid, pid) = ExtractVidPid(device);
        var interfaceId = ExtractInterfaceId(device.InstanceId);
        var serialNumber = ExtractValidSerialNumber(device);
        var chipFamily = ResolveChipFamily(vid, pid, device);

        // Tier 1: VID + PID + genuine unique USB serial number
        if (!string.IsNullOrEmpty(vid) && !string.IsNullOrEmpty(pid) && !string.IsNullOrEmpty(serialNumber))
        {
            var stableId = string.IsNullOrEmpty(interfaceId)
                ? $"usb-serial:{vid}:{pid}:{serialNumber}"
                : $"usb-serial:{vid}:{pid}:{serialNumber}:{interfaceId}";

            return new DeviceIdentity
            {
                StableId = stableId,
                Tier = IdentityTier.UniqueUsbSerial,
                Vid = vid,
                Pid = pid,
                UsbSerialNumber = serialNumber,
                InterfaceId = interfaceId,
                ChipFamily = chipFamily,
                Summary = $"Tier 1 (Unique Serial: {serialNumber})"
            };
        }

        // Tier 2: VID + PID + physical USB LocationPath (ideal for CH340 / no-serial adapters)
        var normalizedLocation = NormalizeLocationPath(device.LocationPath);
        if (!string.IsNullOrEmpty(vid) && !string.IsNullOrEmpty(pid) && !string.IsNullOrEmpty(normalizedLocation))
        {
            var stableId = string.IsNullOrEmpty(interfaceId)
                ? $"usb-loc:{vid}:{pid}:{normalizedLocation}"
                : $"usb-loc:{vid}:{pid}:{normalizedLocation}:{interfaceId}";

            return new DeviceIdentity
            {
                StableId = stableId,
                Tier = IdentityTier.UsbLocationPath,
                Vid = vid,
                Pid = pid,
                UsbSerialNumber = null,
                InterfaceId = interfaceId,
                ChipFamily = chipFamily,
                Summary = $"Tier 2 (USB Port Path: {normalizedLocation})"
            };
        }

        // Tier 3: Device type fallback (VID/PID or enumerator + description)
        string fallbackId;
        string fallbackSummary;

        if (!string.IsNullOrEmpty(vid) && !string.IsNullOrEmpty(pid))
        {
            fallbackId = string.IsNullOrEmpty(interfaceId)
                ? $"dev-type:{vid}:{pid}"
                : $"dev-type:{vid}:{pid}:{interfaceId}";
            fallbackSummary = $"Tier 3 (Device Type: {chipFamily} {vid}:{pid})";
        }
        else
        {
            var enumerator = string.IsNullOrWhiteSpace(device.Enumerator) ? "UNKNOWN" : device.Enumerator.Trim().ToUpperInvariant();
            var normalizedDesc = NormalizeToken(
                !string.IsNullOrWhiteSpace(device.Description) ? device.Description : device.FriendlyName);
            fallbackId = $"dev-type:{enumerator}:{normalizedDesc}";
            fallbackSummary = $"Tier 3 (Fallback: {enumerator} / {chipFamily})";
        }

        return new DeviceIdentity
        {
            StableId = fallbackId,
            Tier = IdentityTier.DeviceTypeFallback,
            Vid = vid,
            Pid = pid,
            UsbSerialNumber = null,
            InterfaceId = interfaceId,
            ChipFamily = chipFamily,
            Summary = fallbackSummary
        };
    }

    public static (string? Vid, string? Pid) ExtractVidPid(SerialDeviceInfo device)
    {
        IEnumerable<string?> candidates =
        [
            device.InstanceId,
            device.ParentInstanceId,
            .. device.HardwareIds
        ];

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            // Standard USB: VID_1A86&PID_7523  or  FTDIBUS: VID_0403+PID_6001+SERIAL
            var match = VidPidRegex().Match(candidate);
            if (match.Success)
            {
                return (
                    match.Groups["vid"].Value.ToUpperInvariant(),
                    match.Groups["pid"].Value.ToUpperInvariant());
            }
        }

        return (null, null);
    }

    public static string? ExtractInterfaceId(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return null;
        }

        var match = InterfaceRegex().Match(instanceId);
        return match.Success ? $"MI_{match.Groups["mi"].Value.ToUpperInvariant()}" : null;
    }

    public static string? ExtractValidSerialNumber(SerialDeviceInfo device)
    {
        // 1. FTDIBUS format: FTDIBUS\VID_0403+PID_6001+AB0K1234A\0000
        var ftdiSerial = ExtractFtdiSerial(device.InstanceId);
        if (IsValidHardwareSerial(ftdiSerial))
        {
            return ftdiSerial!.Trim().ToUpperInvariant();
        }

        // 2. Direct USB instance ID: USB\VID_xxxx&PID_yyyy\<SERIAL>
        // (Only when it is NOT an MI_xx child interface; MI_xx children always have Windows-generated '&' IDs.)
        var directSerial = ExtractUsbInstanceSerial(device.InstanceId);
        if (IsValidHardwareSerial(directSerial))
        {
            return directSerial!.Trim().ToUpperInvariant();
        }

        // 3. Parent USB device node (for composite CDC devices like ESP32-S3, RP2040, STM32, Arduino)
        var parentSerial = ExtractUsbInstanceSerial(device.ParentInstanceId);
        if (IsValidHardwareSerial(parentSerial))
        {
            return parentSerial!.Trim().ToUpperInvariant();
        }

        return null;
    }

    public static bool IsValidHardwareSerial(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        var trimmed = candidate.Trim();

        // Windows generates instance IDs containing '&' (e.g. "5&12a34b56&0&2") whenever a USB device has NO hardware iSerialNumber.
        if (trimmed.Contains('&'))
        {
            return false;
        }

        if (trimmed.Length < 3)
        {
            return false;
        }

        if (DummySerialNumbers.Contains(trimmed))
        {
            return false;
        }

        // Reject strings made entirely of a single repeated character (e.g. "0000000", "FFFFFF")
        if (trimmed.All(c => char.ToUpperInvariant(c) == char.ToUpperInvariant(trimmed[0])))
        {
            return false;
        }

        return true;
    }

    private static string? ExtractFtdiSerial(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return null;
        }

        var match = FtdiSerialRegex().Match(instanceId);
        return match.Success ? match.Groups["serial"].Value : null;
    }

    private static string? ExtractUsbInstanceSerial(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return null;
        }

        // Expected shape: USB\VID_xxxx&PID_yyyy\<instanceSegment>
        var parts = instanceId.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return null;
        }

        if (!parts[0].Equals("USB", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Skip composite child interface nodes (e.g. VID_xxxx&PID_yyyy&MI_00) — their serial lives on the parent node
        if (parts[1].Contains("&MI_", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return parts[2];
    }

    private static string ResolveChipFamily(string? vid, string? pid, SerialDeviceInfo device)
    {
        if (!string.IsNullOrEmpty(vid) && !string.IsNullOrEmpty(pid))
        {
            if (KnownChipsByVidPid.TryGetValue((vid, pid), out var exactChip))
            {
                return exactChip;
            }

            if (KnownVendorsByVid.TryGetValue(vid, out var vendorLabel))
            {
                return vendorLabel;
            }
        }

        if (!string.IsNullOrWhiteSpace(device.BusReportedDescription))
        {
            return device.BusReportedDescription.Trim();
        }

        if (!string.IsNullOrWhiteSpace(device.Description))
        {
            return device.Description.Trim();
        }

        if (!string.IsNullOrWhiteSpace(device.FriendlyName))
        {
            return device.FriendlyName.Trim();
        }

        return "Serial Device";
    }

    private static string? NormalizeLocationPath(string? locationPath)
    {
        if (string.IsNullOrWhiteSpace(locationPath))
        {
            return null;
        }

        var trimmed = locationPath.Trim().ToUpperInvariant();
        // Only treat USB-rooted location paths as Tier 2 USB paths
        if (!trimmed.Contains("USB", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return trimmed;
    }

    private static string NormalizeToken(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return "SERIAL";
        }

        var cleaned = NonAlphaNumRegex().Replace(input.Trim().ToUpperInvariant(), "_").Trim('_');
        return string.IsNullOrEmpty(cleaned) ? "SERIAL" : cleaned;
    }

    [GeneratedRegex(@"VID_(?<vid>[0-9A-Fa-f]{4})[&+]PID_(?<pid>[0-9A-Fa-f]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPidRegex();

    [GeneratedRegex(@"&MI_(?<mi>[0-9A-Fa-f]{2})", RegexOptions.IgnoreCase)]
    private static partial Regex InterfaceRegex();

    [GeneratedRegex(@"^FTDIBUS\\VID_[0-9A-Fa-f]{4}\+PID_[0-9A-Fa-f]{4}\+(?<serial>[^\\]+)\\", RegexOptions.IgnoreCase)]
    private static partial Regex FtdiSerialRegex();

    [GeneratedRegex(@"[^A-Z0-9]+")]
    private static partial Regex NonAlphaNumRegex();
}
