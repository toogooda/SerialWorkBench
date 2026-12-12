using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Persistence;

namespace SerialWorkBench.Tests;

public sealed class JsonDeviceProfileStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _filePath;

    public JsonDeviceProfileStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SerialWorkBenchTests_" + Guid.NewGuid().ToString("N"));
        _filePath = Path.Combine(_tempDir, "devices.json");
    }

    [Fact]
    public void LoadAll_WhenFileDoesNotExist_ReturnsEmptyDictionary()
    {
        var store = new JsonDeviceProfileStore(_filePath);
        var loaded = store.LoadAll();
        Assert.Empty(loaded);
    }

    [Fact]
    public void SaveAllAndLoadAll_RoundTripsProfilesAndSerialSettings()
    {
        var store = new JsonDeviceProfileStore(_filePath);

        var profiles = new[]
        {
            new DeviceProfile
            {
                StableId = "usb-serial:0403:6001:A19OWJ35A",
                DisplayName = "LoRa Gateway",
                ColorHex = "#60A5FA",
                IsEnabled = true,
                IdentityTier = IdentityTier.UniqueUsbSerial,
                ChipFamily = "FTDI FT232R",
                LastKnownPortName = "COM7",
                Settings = new SerialPortSettings
                {
                    BaudRate = 921600,
                    DataBits = 7,
                    Parity = SerialParity.Even,
                    StopBits = SerialStopBits.Two,
                    Handshake = SerialHandshake.RequestToSend,
                    DtrEnable = true,
                    RtsEnable = false,
                    LineEndingMode = SerialLineEndingMode.LfOnly,
                    AutoReconnect = false
                }
            },
            new DeviceProfile
            {
                StableId = "usb-loc:1A86:7523:PCIROOT(0)#PCI(0801)#PCI(0004)#USBROOT(0)#USB(1)",
                DisplayName = "CH340 Node 1",
                ColorHex = "#FBBF24",
                IsEnabled = false,
                IdentityTier = IdentityTier.UsbLocationPath,
                ChipFamily = "WCH CH340",
                LastKnownPortName = "COM16"
            }
        };

        store.SaveAll(profiles);
        var loaded = store.LoadAll();

        Assert.Equal(2, loaded.Count);
        var gw = loaded["usb-serial:0403:6001:A19OWJ35A"];
        Assert.Equal("LoRa Gateway", gw.DisplayName);
        Assert.Equal("#60A5FA", gw.ColorHex);
        Assert.True(gw.IsEnabled);
        Assert.Equal(921600, gw.Settings.BaudRate);
        Assert.Equal(7, gw.Settings.DataBits);
        Assert.Equal(SerialParity.Even, gw.Settings.Parity);
        Assert.Equal(SerialStopBits.Two, gw.Settings.StopBits);
        Assert.Equal(SerialHandshake.RequestToSend, gw.Settings.Handshake);
        Assert.True(gw.Settings.DtrEnable);
        Assert.False(gw.Settings.AutoReconnect);
        Assert.Equal("7E2", gw.Settings.FormatCompactSummary());
    }

    [Fact]
    public void LoadAll_WhenJsonIsCorrupt_ReturnsEmptyWithoutThrowing()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(_filePath, "{ not valid json !!!");

        var store = new JsonDeviceProfileStore(_filePath);
        var loaded = store.LoadAll();

        Assert.Empty(loaded);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
