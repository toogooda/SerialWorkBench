using SerialWorkBench.Core.Identity;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Tests;

public sealed class DeviceIdentityResolverTests
{
    [Fact]
    public void Resolve_FtdiSingleChannelWithUniqueSerial_ReturnsTier1()
    {
        var dev = new SerialDeviceInfo
        {
            PortName = "COM4",
            FriendlyName = "USB Serial Port (COM4)",
            Description = "USB Serial Port",
            Manufacturer = "FTDI",
            Enumerator = "FTDIBUS",
            InstanceId = @"FTDIBUS\VID_0403+PID_6001+AB0K9876A\0000",
            ParentInstanceId = @"USB\VID_0403&PID_6001\AB0K9876",
            LocationPath = "PCIROOT(0)#PCI(1400)#USBROOT(0)#USB(3)"
        };

        var id = DeviceIdentityResolver.Resolve(dev);

        Assert.Equal(IdentityTier.UniqueUsbSerial, id.Tier);
        Assert.Equal("0403", id.Vid);
        Assert.Equal("6001", id.Pid);
        Assert.Equal("AB0K9876A", id.UsbSerialNumber);
        Assert.Equal("FTDI FT232R", id.ChipFamily);
        Assert.Equal("usb-serial:0403:6001:AB0K9876A", id.StableId);
    }

    [Fact]
    public void Resolve_FtdiDualChannel_ProducesDistinctTier1IdsPerChannel()
    {
        var channelA = new SerialDeviceInfo
        {
            PortName = "COM5",
            Enumerator = "FTDIBUS",
            InstanceId = @"FTDIBUS\VID_0403+PID_6010+FT887766A\0000"
        };
        var channelB = new SerialDeviceInfo
        {
            PortName = "COM6",
            Enumerator = "FTDIBUS",
            InstanceId = @"FTDIBUS\VID_0403+PID_6010+FT887766B\0000"
        };

        var idA = DeviceIdentityResolver.Resolve(channelA);
        var idB = DeviceIdentityResolver.Resolve(channelB);

        Assert.Equal(IdentityTier.UniqueUsbSerial, idA.Tier);
        Assert.Equal(IdentityTier.UniqueUsbSerial, idB.Tier);
        Assert.NotEqual(idA.StableId, idB.StableId);
    }

    [Fact]
    public void Resolve_CompositeEsp32Cdc_UsesParentUsbSerialAndInterfaceSuffix()
    {
        var dev = new SerialDeviceInfo
        {
            PortName = "COM11",
            FriendlyName = "USB Serial Device (COM11)",
            Description = "USB Serial Device",
            Enumerator = "USB",
            InstanceId = @"USB\VID_303A&PID_1001&MI_00\6&2A3B4C5D&0&0000",
            ParentInstanceId = @"USB\VID_303A&PID_1001\DC:54:75:C1:22:33",
            LocationPath = "PCIROOT(0)#PCI(1400)#USBROOT(0)#USB(5)#USBMI(0)"
        };

        var id = DeviceIdentityResolver.Resolve(dev);

        Assert.Equal(IdentityTier.UniqueUsbSerial, id.Tier);
        Assert.Equal("303A", id.Vid);
        Assert.Equal("1001", id.Pid);
        Assert.Equal("DC:54:75:C1:22:33", id.UsbSerialNumber);
        Assert.Equal("MI_00", id.InterfaceId);
        Assert.Equal("Espressif ESP32 USB-JTAG/Serial", id.ChipFamily);
        Assert.Equal("usb-serial:303A:1001:DC:54:75:C1:22:33:MI_00", id.StableId);
    }

    [Fact]
    public void Resolve_Ch340WithoutSerial_WithLocationPath_ReturnsTier2()
    {
        var dev = new SerialDeviceInfo
        {
            PortName = "COM7",
            FriendlyName = "USB-SERIAL CH340 (COM7)",
            Description = "USB-SERIAL CH340",
            Manufacturer = "wch.cn",
            Enumerator = "USB",
            InstanceId = @"USB\VID_1A86&PID_7523\5&1A2B3C4D&0&2",
            LocationPath = "PCIROOT(0)#PCI(1400)#USBROOT(0)#USB(2)#USB(4)"
        };

        var id = DeviceIdentityResolver.Resolve(dev);

        Assert.Equal(IdentityTier.UsbLocationPath, id.Tier);
        Assert.Equal("1A86", id.Vid);
        Assert.Equal("7523", id.Pid);
        Assert.Null(id.UsbSerialNumber);
        Assert.Equal("WCH CH340", id.ChipFamily);
        Assert.Equal("usb-loc:1A86:7523:PCIROOT(0)#PCI(1400)#USBROOT(0)#USB(2)#USB(4)", id.StableId);
    }

    [Fact]
    public void Resolve_Ch340WithoutSerialAndNoLocationPath_ReturnsTier3DeviceType()
    {
        var dev = new SerialDeviceInfo
        {
            PortName = "COM8",
            FriendlyName = "USB-SERIAL CH340 (COM8)",
            Description = "USB-SERIAL CH340",
            Enumerator = "USB",
            InstanceId = @"USB\VID_1A86&PID_7523\5&1A2B3C4D&0&2",
            LocationPath = null
        };

        var id = DeviceIdentityResolver.Resolve(dev);

        Assert.Equal(IdentityTier.DeviceTypeFallback, id.Tier);
        Assert.Equal("WCH CH340", id.ChipFamily);
        Assert.Equal("dev-type:1A86:7523", id.StableId);
    }

    [Theory]
    [InlineData("0001")]
    [InlineData("12345678")]
    [InlineData("00000000")]
    [InlineData("FFFFFFF")]
    [InlineData("5&1A2B3C4D&0&2")]
    public void Resolve_DummyOrSynthesizedSerial_FallsBackToTier2(string fakeSerial)
    {
        var dev = new SerialDeviceInfo
        {
            PortName = "COM9",
            Enumerator = "USB",
            InstanceId = $@"USB\VID_10C4&PID_EA60\{fakeSerial}",
            LocationPath = "PCIROOT(0)#PCI(1400)#USBROOT(0)#USB(1)"
        };

        var id = DeviceIdentityResolver.Resolve(dev);

        Assert.Equal(IdentityTier.UsbLocationPath, id.Tier);
        Assert.Null(id.UsbSerialNumber);
        Assert.Equal("Silicon Labs CP210x", id.ChipFamily);
    }

    [Fact]
    public void Resolve_BluetoothSerialPort_ReturnsTier3Fallback()
    {
        var dev = new SerialDeviceInfo
        {
            PortName = "COM3",
            FriendlyName = "Standard Serial over Bluetooth link (COM3)",
            Description = "Standard Serial over Bluetooth link",
            Enumerator = "BTHENUM",
            InstanceId = @"BTHENUM\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&0000\7&123456&0&000000000000_00000000"
        };

        var id = DeviceIdentityResolver.Resolve(dev);

        Assert.Equal(IdentityTier.DeviceTypeFallback, id.Tier);
        Assert.Null(id.Vid);
        Assert.Null(id.Pid);
        Assert.Equal("dev-type:BTHENUM:STANDARD_SERIAL_OVER_BLUETOOTH_LINK", id.StableId);
    }
}
