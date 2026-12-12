using SerialWorkBench.Core.Filtering;
using SerialWorkBench.Core.Persistence;

namespace SerialWorkBench.Tests;

public sealed class JsonFilterConfigStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _filePath;

    public JsonFilterConfigStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SerialWorkBenchFilterTests_" + Guid.NewGuid().ToString("N"));
        _filePath = Path.Combine(_tempDir, "filters.json");
    }

    [Fact]
    public void Load_WhenMissing_ReturnsDefaultRules()
    {
        var store = new JsonFilterConfigStore(_filePath);
        var config = store.Load();

        Assert.NotEmpty(config.Rules);
        Assert.All(config.Rules, r => Assert.True(r.IsBuiltIn));
        Assert.Empty(config.DeviceOverrides);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsCustomRulesAndDeviceOverrides()
    {
        var store = new JsonFilterConfigStore(_filePath);
        var config = DeviceFilterConfiguration.CreateDefault();
        config.Rules.Add(new DeviceFilterRule
        {
            Id = "custom-ppk2",
            Name = "Hide PPK2",
            IsEnabled = true,
            IsBuiltIn = false,
            Action = FilterAction.Exclude,
            Field = FilterField.VidPid,
            Pattern = "1915:C00A"
        });
        config.DeviceOverrides["usb-serial:1915:C00A:D53077C39451:MI_01"] = DeviceOverrideMode.AlwaysHide;
        config.DeviceOverrides["usb-serial:0403:6001:A19OWJ35A"] = DeviceOverrideMode.Auto; // should be omitted

        store.Save(config);
        var loaded = store.Load();

        Assert.Contains(loaded.Rules, r => r.Id == "custom-ppk2" && r.Pattern == "1915:C00A");
        Assert.Single(loaded.DeviceOverrides);
        Assert.Equal(
            DeviceOverrideMode.AlwaysHide,
            loaded.DeviceOverrides["usb-serial:1915:C00A:D53077C39451:MI_01"]);
    }

    [Fact]
    public void Load_WhenCorrupt_FallsBackToDefaultRules()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(_filePath, "<<<corrupt>>>");

        var store = new JsonFilterConfigStore(_filePath);
        var config = store.Load();

        Assert.NotEmpty(config.Rules);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
