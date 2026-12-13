using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Persistence;

namespace SerialWorkBench.Tests;

public sealed class JsonAppSettingsStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _filePath;

    public JsonAppSettingsStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SerialWorkBenchSettingsTests_" + Guid.NewGuid().ToString("N"));
        _filePath = Path.Combine(_tempDir, "settings.json");
    }

    [Fact]
    public void Load_WhenMissing_ReturnsSanitizedDefaults()
    {
        var store = new JsonAppSettingsStore(_filePath);
        var settings = store.Load();

        Assert.Equal(13.0, settings.TerminalFontSize);
        Assert.Equal(512, settings.MaxLineLength);
        Assert.Equal(5_000, settings.MaxScrollbackLines);
        Assert.True(settings.ShowSystemMessages);
        Assert.Equal(TimestampDisplayMode.WallClock, settings.TimestampMode);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAndClampsOutOfRangeValues()
    {
        var store = new JsonAppSettingsStore(_filePath);
        store.Save(new AppSettings
        {
            TerminalFontSize = 99.0, // should clamp to 24
            TimestampMode = TimestampDisplayMode.WallClockAndDelta,
            MaxLineLength = 512,
            SidebarWidth = 410,
            WindowWidth = 1440,
            WindowHeight = 900
        });

        var loaded = store.Load();
        Assert.Equal(24.0, loaded.TerminalFontSize);
        Assert.Equal(TimestampDisplayMode.WallClockAndDelta, loaded.TimestampMode);
        Assert.Equal(512, loaded.MaxLineLength);
        Assert.Equal(410, loaded.SidebarWidth);
        Assert.Equal(1440, loaded.WindowWidth);
        Assert.Equal(900, loaded.WindowHeight);
    }

    [Fact]
    public void Load_WhenCorrupt_ReturnsDefaultsWithoutThrowing()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(_filePath, "%%%broken%%%");

        var store = new JsonAppSettingsStore(_filePath);
        var loaded = store.Load();

        Assert.Equal(13.0, loaded.TerminalFontSize);
        Assert.Equal(512, loaded.MaxLineLength);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
