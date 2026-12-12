using SerialWorkBench.Core.Filtering;
using SerialWorkBench.Core.Identity;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Tests;

public sealed class DeviceFilterEvaluatorTests
{
    [Fact]
    public void DefaultConfig_HidesBluetoothAmtModemAcpiAndRootPorts()
    {
        var config = DeviceFilterConfiguration.CreateDefault();

        var clutterDevices = new[]
        {
            new SerialDeviceInfo
            {
                PortName = "COM3",
                FriendlyName = "Standard Serial over Bluetooth link (COM3)",
                Description = "Standard Serial over Bluetooth link",
                Enumerator = "BTHENUM",
                InstanceId = @"BTHENUM\{00001101}\1"
            },
            new SerialDeviceInfo
            {
                PortName = "COM4",
                FriendlyName = "Intel(R) Active Management Technology - SOL (COM4)",
                Description = "Intel(R) Active Management Technology - SOL",
                Enumerator = "PCI",
                InstanceId = @"PCI\VEN_8086&DEV_1234\1"
            },
            new SerialDeviceInfo
            {
                PortName = "COM1",
                FriendlyName = "Communications Port (COM1)",
                Description = "Communications Port",
                Enumerator = "ACPI",
                InstanceId = @"ACPI\PNP0501\1"
            },
            new SerialDeviceInfo
            {
                PortName = "COM10",
                FriendlyName = "com0com - serial port emulator (COM10)",
                Description = "com0com - serial port emulator",
                Enumerator = "ROOT",
                InstanceId = @"ROOT\PORTS\0000"
            },
            new SerialDeviceInfo
            {
                PortName = "COM12",
                FriendlyName = "USB Soft Data Fax Modem (COM12)",
                Description = "USB Soft Data Fax Modem",
                Enumerator = "USB",
                InstanceId = @"USB\VID_0572&PID_1329\1234"
            }
        };

        foreach (var dev in clutterDevices)
        {
            var id = DeviceIdentityResolver.Resolve(dev);
            var decision = DeviceFilterEvaluator.Evaluate(dev, id, config);
            Assert.False(decision.IsVisible, $"Expected {dev.FriendlyName} to be hidden by default rules.");
            Assert.NotNull(decision.MatchedRuleId);
        }
    }

    [Fact]
    public void DefaultConfig_ShowsNormalUsbMicrocontrollerPorts()
    {
        var config = DeviceFilterConfiguration.CreateDefault();

        var ch340 = new SerialDeviceInfo
        {
            PortName = "COM16",
            FriendlyName = "USB-SERIAL CH340 (COM16)",
            Description = "USB-SERIAL CH340",
            Manufacturer = "wch.cn",
            Enumerator = "USB",
            InstanceId = @"USB\VID_1A86&PID_7523\6&19880B47&0&1",
            LocationPath = "PCIROOT(0)#PCI(0801)#PCI(0004)#USBROOT(0)#USB(1)"
        };

        var decision = DeviceFilterEvaluator.Evaluate(ch340, DeviceIdentityResolver.Resolve(ch340), config);
        Assert.True(decision.IsVisible);
    }

    [Fact]
    public void CustomVidPidExcludeRule_HidesMatchingDevice()
    {
        var config = DeviceFilterConfiguration.CreateDefault();
        config.Rules.Add(new DeviceFilterRule
        {
            Id = "custom-ppk2",
            Name = "Hide PPK2",
            IsEnabled = true,
            Action = FilterAction.Exclude,
            Field = FilterField.VidPid,
            Pattern = "1915:C00A"
        });

        var ppk2 = new SerialDeviceInfo
        {
            PortName = "COM5",
            FriendlyName = "nRF Connect USB CDC ACM (COM5)",
            BusReportedDescription = "PPK2",
            Enumerator = "USB",
            InstanceId = @"USB\VID_1915&PID_C00A&MI_01\7&20348CD5&2&0001",
            ParentInstanceId = @"USB\VID_1915&PID_C00A\D53077C39451"
        };

        var decision = DeviceFilterEvaluator.Evaluate(ppk2, DeviceIdentityResolver.Resolve(ppk2), config);
        Assert.False(decision.IsVisible);
        Assert.Equal("Hide PPK2", decision.MatchedRuleName);
    }

    [Fact]
    public void IncludeRule_OverridesExcludeRule()
    {
        var config = DeviceFilterConfiguration.CreateDefault();
        config.Rules.Add(new DeviceFilterRule
        {
            Id = "allow-bt-hc05",
            Name = "Allow HC-05 Bluetooth",
            IsEnabled = true,
            Action = FilterAction.Include,
            Field = FilterField.DescriptionOrName,
            Pattern = "HC-05"
        });

        var btDevice = new SerialDeviceInfo
        {
            PortName = "COM8",
            FriendlyName = "HC-05 Bluetooth Link (COM8)",
            Description = "HC-05 Bluetooth Link",
            Enumerator = "BTHENUM",
            InstanceId = @"BTHENUM\{00001101}\9"
        };

        var decision = DeviceFilterEvaluator.Evaluate(btDevice, DeviceIdentityResolver.Resolve(btDevice), config);
        Assert.True(decision.IsVisible);
        Assert.Equal("allow-bt-hc05", decision.MatchedRuleId);
    }

    [Fact]
    public void PerDeviceOverride_AlwaysShowAndAlwaysHideTakeHighestPrecedence()
    {
        var config = DeviceFilterConfiguration.CreateDefault();

        var btDevice = new SerialDeviceInfo
        {
            PortName = "COM3",
            FriendlyName = "Standard Serial over Bluetooth link (COM3)",
            Description = "Standard Serial over Bluetooth link",
            Enumerator = "BTHENUM",
            InstanceId = @"BTHENUM\{00001101}\1"
        };
        var btId = DeviceIdentityResolver.Resolve(btDevice);

        config.DeviceOverrides[btId.StableId] = DeviceOverrideMode.AlwaysShow;
        var shown = DeviceFilterEvaluator.Evaluate(btDevice, btId, config);
        Assert.True(shown.IsVisible);
        Assert.Equal(DeviceOverrideMode.AlwaysShow, shown.OverrideMode);

        var ftdi = new SerialDeviceInfo
        {
            PortName = "COM7",
            FriendlyName = "USB Serial Port (COM7)",
            Enumerator = "FTDIBUS",
            InstanceId = @"FTDIBUS\VID_0403+PID_6001+A19OWJ35A\0000"
        };
        var ftdiId = DeviceIdentityResolver.Resolve(ftdi);

        config.DeviceOverrides[ftdiId.StableId] = DeviceOverrideMode.AlwaysHide;
        var hidden = DeviceFilterEvaluator.Evaluate(ftdi, ftdiId, config);
        Assert.False(hidden.IsVisible);
        Assert.Equal(DeviceOverrideMode.AlwaysHide, hidden.OverrideMode);
    }

    [Fact]
    public void InvalidRegexPattern_DoesNotThrowAndIsRejectedByValidator()
    {
        Assert.False(DeviceFilterEvaluator.IsValidPattern("[unclosed(", useRegex: true));
        Assert.True(DeviceFilterEvaluator.IsValidPattern("[unclosed(", useRegex: false));

        var config = new DeviceFilterConfiguration
        {
            Rules =
            [
                new DeviceFilterRule
                {
                    Id = "bad-regex",
                    Name = "Broken",
                    IsEnabled = true,
                    Action = FilterAction.Exclude,
                    Field = FilterField.DescriptionOrName,
                    Pattern = "[unclosed(",
                    UseRegex = true
                }
            ]
        };

        var dev = new SerialDeviceInfo { PortName = "COM7", FriendlyName = "USB Serial Port (COM7)" };
        var decision = DeviceFilterEvaluator.Evaluate(dev, DeviceIdentityResolver.Resolve(dev), config);
        Assert.True(decision.IsVisible);
    }
}
