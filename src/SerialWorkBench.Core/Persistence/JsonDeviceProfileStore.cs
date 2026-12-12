using System.Text.Json;
using System.Text.Json.Serialization;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Core.Persistence;

public interface IDeviceProfileStore
{
    IReadOnlyDictionary<string, DeviceProfile> LoadAll();
    void SaveAll(IEnumerable<DeviceProfile> profiles);
    string FilePath { get; }
}

/// <summary>
/// Persists device profiles as human-readable JSON with atomic temp-file replacement.
/// Defaults to %AppData%\SerialWorkBench\devices.json.
/// </summary>
public sealed class JsonDeviceProfileStore : IDeviceProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _gate = new();

    public string FilePath { get; }

    public JsonDeviceProfileStore(string? filePath = null)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            FilePath = filePath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            FilePath = Path.Combine(appData, "SerialWorkBench", "devices.json");
        }
    }

    public IReadOnlyDictionary<string, DeviceProfile> LoadAll()
    {
        lock (_gate)
        {
            if (!File.Exists(FilePath))
            {
                return new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase);
            }

            try
            {
                var json = File.ReadAllText(FilePath);
                var document = JsonSerializer.Deserialize<DeviceProfileDocument>(json, JsonOptions);
                var result = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase);

                if (document?.Profiles is null)
                {
                    return result;
                }

                foreach (var profile in document.Profiles)
                {
                    if (!string.IsNullOrWhiteSpace(profile.StableId))
                    {
                        result[profile.StableId] = profile;
                    }
                }

                return result;
            }
            catch (Exception)
            {
                // Corrupt or unreadable JSON should never crash startup; fall back cleanly.
                return new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    public void SaveAll(IEnumerable<DeviceProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        lock (_gate)
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var document = new DeviceProfileDocument
            {
                SchemaVersion = 1,
                Profiles = profiles
                    .Where(p => !string.IsNullOrWhiteSpace(p.StableId))
                    .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            };

            var json = JsonSerializer.Serialize(document, JsonOptions);
            var tempPath = FilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FilePath, overwrite: true);
        }
    }

    private sealed class DeviceProfileDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public List<DeviceProfile> Profiles { get; set; } = [];
    }
}
