using System.Text.Json;
using System.Text.Json.Serialization;
using SerialWorkBench.Core.Filtering;

namespace SerialWorkBench.Core.Persistence;

public interface IFilterConfigStore
{
    DeviceFilterConfiguration Load();
    void Save(DeviceFilterConfiguration configuration);
    string FilePath { get; }
}

/// <summary>
/// Persists device filter rules and per-device overrides as human-readable JSON.
/// Defaults to %AppData%\SerialWorkBench\filters.json.
/// </summary>
public sealed class JsonFilterConfigStore : IFilterConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _gate = new();

    public string FilePath { get; }

    public JsonFilterConfigStore(string? filePath = null)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            FilePath = filePath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            FilePath = Path.Combine(appData, "SerialWorkBench", "filters.json");
        }
    }

    public DeviceFilterConfiguration Load()
    {
        lock (_gate)
        {
            if (!File.Exists(FilePath))
            {
                return DeviceFilterConfiguration.CreateDefault();
            }

            try
            {
                var json = File.ReadAllText(FilePath);
                var doc = JsonSerializer.Deserialize<FilterConfigDocument>(json, JsonOptions);
                if (doc is null)
                {
                    return DeviceFilterConfiguration.CreateDefault();
                }

                var overrides = new Dictionary<string, DeviceOverrideMode>(StringComparer.OrdinalIgnoreCase);
                if (doc.DeviceOverrides is not null)
                {
                    foreach (var kvp in doc.DeviceOverrides)
                    {
                        if (!string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value != DeviceOverrideMode.Auto)
                        {
                            overrides[kvp.Key] = kvp.Value;
                        }
                    }
                }

                return new DeviceFilterConfiguration
                {
                    Rules = doc.Rules ?? [],
                    DeviceOverrides = overrides
                };
            }
            catch (Exception)
            {
                return DeviceFilterConfiguration.CreateDefault();
            }
        }
    }

    public void Save(DeviceFilterConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        lock (_gate)
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var cleanedOverrides = configuration.DeviceOverrides
                .Where(kvp => !string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value != DeviceOverrideMode.Auto)
                .OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);

            var doc = new FilterConfigDocument
            {
                SchemaVersion = 1,
                Rules = configuration.Rules.ToList(),
                DeviceOverrides = cleanedOverrides
            };

            var json = JsonSerializer.Serialize(doc, JsonOptions);
            var tempPath = FilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FilePath, overwrite: true);
        }
    }

    private sealed class FilterConfigDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public List<DeviceFilterRule>? Rules { get; set; }
        public Dictionary<string, DeviceOverrideMode>? DeviceOverrides { get; set; }
    }
}
