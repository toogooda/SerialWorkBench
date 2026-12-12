using SerialWorkBench.Core.Identity;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Tests;

public sealed class DeviceProfileMatcherTests
{
    [Fact]
    public void FindExactMatch_Tier1FtdiMovedToDifferentComAndUsbPort_MatchesExactProfile()
    {
        var saved = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase)
        {
            ["usb-serial:0403:6001:A19OWJ35A"] = new DeviceProfile
            {
                StableId = "usb-serial:0403:6001:A19OWJ35A",
                DisplayName = "LoRa Router",
                ColorHex = "#34D399",
                IdentityTier = IdentityTier.UniqueUsbSerial,
                ChipFamily = "FTDI FT232R",
                Vid = "0403",
                Pid = "6001",
                LastKnownPortName = "COM7"
            }
        };

        var repluggedOnDifferentPort = new SerialDeviceInfo
        {
            PortName = "COM22",
            Enumerator = "FTDIBUS",
            InstanceId = @"FTDIBUS\VID_0403+PID_6001+A19OWJ35A\0000",
            LocationPath = "PCIROOT(0)#PCI(0803)#PCI(0004)#USBROOT(0)#USB(9)"
        };

        var id = DeviceIdentityResolver.Resolve(repluggedOnDifferentPort);
        var match = DeviceProfileMatcher.FindExactMatch(id, saved);

        Assert.NotNull(match);
        Assert.Equal("LoRa Router", match.DisplayName);
        Assert.Equal("#34D399", match.ColorHex);
    }

    [Fact]
    public void FindExactMatch_Tier2Ch340RenumberedOnSameUsbPort_MatchesExactProfile()
    {
        var loc = "PCIROOT(0)#PCI(0801)#PCI(0004)#USBROOT(0)#USB(1)";
        var stableId = $"usb-loc:1A86:7523:{loc}";

        var saved = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase)
        {
            [stableId] = new DeviceProfile
            {
                StableId = stableId,
                DisplayName = "Prod Gateway",
                ColorHex = "#C084FC",
                IdentityTier = IdentityTier.UsbLocationPath,
                ChipFamily = "WCH CH340",
                Vid = "1A86",
                Pid = "7523",
                LastKnownPortName = "COM16"
            }
        };

        var afterReboot = new SerialDeviceInfo
        {
            PortName = "COM29",
            Enumerator = "USB",
            InstanceId = @"USB\VID_1A86&PID_7523\6&19880B47&0&1",
            LocationPath = loc
        };

        var match = DeviceProfileMatcher.FindExactMatch(DeviceIdentityResolver.Resolve(afterReboot), saved);
        Assert.NotNull(match);
        Assert.Equal("Prod Gateway", match.DisplayName);
    }

    [Fact]
    public void FindCompatibleOfflineProfiles_Ch340MovedToNewUsbPort_SuggestsOfflineCh340Only()
    {
        var offlineCh340OldPort = new DeviceProfile
        {
            StableId = "usb-loc:1A86:7523:PCIROOT(0)#PCI(0801)#USB(1)",
            DisplayName = "Prod Gateway",
            ColorHex = "#C084FC",
            IdentityTier = IdentityTier.UsbLocationPath,
            ChipFamily = "WCH CH340",
            // Intentionally leave Vid/Pid null to also verify backwards-compatible StableId parsing!
            Vid = null,
            Pid = null,
            LastKnownPortName = "COM16",
            LastSeenUtc = DateTimeOffset.UtcNow.AddMinutes(-5)
        };

        var onlineCh340 = new DeviceProfile
        {
            StableId = "usb-loc:1A86:7523:PCIROOT(0)#PCI(0803)#USB(1)",
            DisplayName = "Test Gateway",
            ColorHex = "#22D3EE",
            IdentityTier = IdentityTier.UsbLocationPath,
            ChipFamily = "WCH CH340",
            Vid = "1A86",
            Pid = "7523",
            LastKnownPortName = "COM17"
        };

        var offlineFtdi = new DeviceProfile
        {
            StableId = "usb-serial:0403:6001:A19OWJ35A",
            DisplayName = "FTDI Node",
            ColorHex = "#34D399",
            IdentityTier = IdentityTier.UniqueUsbSerial,
            ChipFamily = "FTDI FT232R",
            Vid = "0403",
            Pid = "6001",
            LastKnownPortName = "COM7"
        };

        var allProfiles = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase)
        {
            [offlineCh340OldPort.StableId] = offlineCh340OldPort,
            [onlineCh340.StableId] = onlineCh340,
            [offlineFtdi.StableId] = offlineFtdi
        };

        var movedCh340 = new SerialDeviceInfo
        {
            PortName = "COM25",
            Enumerator = "USB",
            InstanceId = @"USB\VID_1A86&PID_7523\6&NEWPORT&0&4",
            LocationPath = "PCIROOT(0)#PCI(0801)#USB(4)"
        };
        var movedId = DeviceIdentityResolver.Resolve(movedCh340);

        var onlineIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            onlineCh340.StableId,
            movedId.StableId
        };

        var candidates = DeviceProfileMatcher.FindCompatibleOfflineProfiles(movedId, allProfiles, onlineIds);

        Assert.Single(candidates);
        Assert.Equal("Prod Gateway", candidates[0].DisplayName);

        // Adopt offline profile onto the new USB port
        var adopted = DeviceProfileMatcher.AdoptProfile(candidates[0], movedCh340, movedId);
        Assert.Equal(movedId.StableId, adopted.StableId);
        Assert.Equal("Prod Gateway", adopted.DisplayName);
        Assert.Equal("#C084FC", adopted.ColorHex);
        Assert.Equal("COM25", adopted.LastKnownPortName);
        Assert.Equal("1A86", adopted.Vid);
        Assert.Equal("7523", adopted.Pid);
    }
}
