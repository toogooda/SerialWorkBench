using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialWorkBench.Core.Filtering;
using SerialWorkBench.Core.Identity;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Persistence;
using SerialWorkBench.Hardware.Discovery;

namespace SerialWorkBench.App.ViewModels;

public sealed record PreviewTerminalLine(string Timestamp, string PortLabel, string Message, string ColorHex);
public sealed record DetectedSerialDevice(SerialDeviceInfo DeviceInfo, DeviceIdentity Identity);

public sealed partial class MainViewModel : ObservableObject
{
    private readonly ISerialPortEnumerator _enumerator;
    private readonly IDeviceProfileStore _profileStore;
    private readonly IFilterConfigStore _filterStore;
    private readonly Dictionary<string, DeviceProfile> _profilesById;
    private List<DetectedSerialDevice> _allDetectedDevices = [];

    public event Action<PortItemViewModel>? OpenPortSettingsRequested;
    public event Action? OpenFilterSettingsRequested;
    public event EventHandler? DetectedDevicesChanged;

    public DeviceFilterConfiguration FilterConfiguration { get; private set; }
    public IReadOnlyList<DetectedSerialDevice> AllDetectedDevices => _allDetectedDevices;

    public ObservableCollection<PortItemViewModel> Ports { get; } = [];
    public ObservableCollection<PreviewTerminalLine> PreviewLines { get; } = [];

    [ObservableProperty]
    private string _statusMessage = "Ready";

    [ObservableProperty]
    private string _hotPlugStatus = "Hot-plug active";

    [ObservableProperty]
    private bool _autoScrollEnabled = true;

    public int DetectedPortCount => Ports.Count;
    public int TotalDetectedPortCount => _allDetectedDevices.Count;
    public int HiddenPortCount => Math.Max(0, TotalDetectedPortCount - DetectedPortCount);
    public bool HasHiddenPorts => HiddenPortCount > 0;
    public int ActivePortCount => Ports.Count(p => p.IsEnabled);
    public bool HasActivePorts => ActivePortCount > 0;
    public bool HasNoPorts => Ports.Count == 0;
    public string EmptyPortsHeadline => HasHiddenPorts ? "All detected ports are filtered out" : "No COM ports detected";
    public string EmptyPortsSubtitle => HasHiddenPorts
        ? $"{HiddenPortCount} COM device(s) are currently hidden by your filter rules. Open Filter Settings to adjust visibility."
        : "Plug in a USB microcontroller or serial adapter — it will appear here automatically.";
    public string FilterButtonText => HasHiddenPorts
        ? $"Filter Settings... ({HiddenPortCount} hidden)"
        : "Filter Settings...";
    public string ProfileStorePath => _profileStore.FilePath;
    public string FilterStorePath => _filterStore.FilePath;

    public MainViewModel(
        ISerialPortEnumerator enumerator,
        IDeviceProfileStore profileStore,
        IFilterConfigStore filterStore)
    {
        _enumerator = enumerator;
        _profileStore = profileStore;
        _filterStore = filterStore;
        _profilesById = new Dictionary<string, DeviceProfile>(_profileStore.LoadAll(), StringComparer.OrdinalIgnoreCase);
        FilterConfiguration = _filterStore.Load();

        RefreshPorts();
    }

    [RelayCommand]
    public void RefreshPorts()
    {
        var rawDevices = _enumerator.EnumeratePorts();
        _allDetectedDevices = rawDevices
            .Select(d => new DetectedSerialDevice(d, DeviceIdentityResolver.Resolve(d)))
            .ToList();

        RebuildVisiblePorts();
        DetectedDevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void NotifyFilterConfigurationChanged(bool resetToDefaults = false)
    {
        if (resetToDefaults)
        {
            FilterConfiguration = DeviceFilterConfiguration.CreateDefault();
        }

        PersistFilterConfig();
        RebuildVisiblePorts();
        DetectedDevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenFilterSettings()
        => OpenFilterSettingsRequested?.Invoke();

    private void RebuildVisiblePorts()
    {
        var existingById = Ports.ToDictionary(p => p.StableId, StringComparer.OrdinalIgnoreCase);
        var updatedList = new List<PortItemViewModel>(_allDetectedDevices.Count);
        var anyNewProfileCreated = false;

        foreach (var entry in _allDetectedDevices)
        {
            var device = entry.DeviceInfo;
            var identity = entry.Identity;
            var decision = DeviceFilterEvaluator.Evaluate(device, identity, FilterConfiguration);

            if (!decision.IsVisible)
            {
                continue;
            }

            if (existingById.TryGetValue(identity.StableId, out var existingVm))
            {
                existingVm.UpdateHardwareSnapshot(device, identity);
                _profilesById[identity.StableId] = existingVm.ToProfile();
                updatedList.Add(existingVm);
                continue;
            }

            if (!_profilesById.TryGetValue(identity.StableId, out var profile))
            {
                var usedColors = _profilesById.Values.Select(p => p.ColorHex)
                    .Concat(updatedList.Select(p => p.ColorHex));

                profile = new DeviceProfile
                {
                    StableId = identity.StableId,
                    DisplayName = SuggestDefaultName(device, identity),
                    ColorHex = PortColorPalette.PickNextColor(usedColors),
                    Settings = new SerialPortSettings(),
                    IsEnabled = false,
                    IdentityTier = identity.Tier,
                    ChipFamily = identity.ChipFamily,
                    LastKnownPortName = device.PortName,
                    LastSeenUtc = DateTimeOffset.UtcNow
                };

                _profilesById[identity.StableId] = profile;
                anyNewProfileCreated = true;
            }
            else
            {
                profile = profile with
                {
                    LastKnownPortName = device.PortName,
                    ChipFamily = identity.ChipFamily,
                    IdentityTier = identity.Tier,
                    LastSeenUtc = DateTimeOffset.UtcNow
                };
                _profilesById[identity.StableId] = profile;
            }

            var vm = new PortItemViewModel(device, identity, profile, OnPortModified, OnOpenPortSettings);
            updatedList.Add(vm);
        }

        Ports.Clear();
        foreach (var item in updatedList)
        {
            Ports.Add(item);
        }

        if (anyNewProfileCreated)
        {
            PersistProfiles();
        }

        UpdateCountersAndPreview();
        StatusMessage = HiddenPortCount > 0
            ? $"Showing {Ports.Count} COM port(s) ({HiddenPortCount} hidden) • {ActivePortCount} active"
            : $"Detected {Ports.Count} COM port(s) • {ActivePortCount} active";
    }

    private void OnPortModified(PortItemViewModel port)
    {
        _profilesById[port.StableId] = port.ToProfile();
        PersistProfiles();
        UpdateCountersAndPreview();
        StatusMessage = $"Saved settings for {port.DisplayName} ({port.PortName})";
    }

    private void OnOpenPortSettings(PortItemViewModel port)
        => OpenPortSettingsRequested?.Invoke(port);

    private void PersistProfiles()
    {
        try
        {
            _profileStore.SaveAll(_profilesById.Values);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Warning: Could not save profiles ({ex.Message})";
        }
    }

    private void PersistFilterConfig()
    {
        try
        {
            _filterStore.Save(FilterConfiguration);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Warning: Could not save filter config ({ex.Message})";
        }
    }

    private void UpdateCountersAndPreview()
    {
        OnPropertyChanged(nameof(DetectedPortCount));
        OnPropertyChanged(nameof(TotalDetectedPortCount));
        OnPropertyChanged(nameof(HiddenPortCount));
        OnPropertyChanged(nameof(HasHiddenPorts));
        OnPropertyChanged(nameof(ActivePortCount));
        OnPropertyChanged(nameof(HasActivePorts));
        OnPropertyChanged(nameof(HasNoPorts));
        OnPropertyChanged(nameof(EmptyPortsHeadline));
        OnPropertyChanged(nameof(EmptyPortsSubtitle));
        OnPropertyChanged(nameof(FilterButtonText));

        PreviewLines.Clear();
        var activePorts = Ports.Where(p => p.IsEnabled).ToList();
        if (activePorts.Count == 0)
        {
            return;
        }

        var now = DateTime.Now;
        var sampleMessages = new[]
        {
            "TX ping seq=42 -> waiting for ACK...",
            "RX <- node 0x01 RSSI=-58 dBm SNR=9.5",
            "ACK ok (12ms) | heap=184KB | Vbat=3.92V",
            "SENSOR temp=23.4C hum=48.1% press=1013.2hPa"
        };

        for (var i = 0; i < activePorts.Count; i++)
        {
            var p = activePorts[i];
            var ts = now.AddMilliseconds(i * 17).ToString("HH:mm:ss.fff");
            var name = string.IsNullOrWhiteSpace(p.DisplayName) ? p.PortName : p.DisplayName.Trim();
            var sample = $"{sampleMessages[i % sampleMessages.Length]}   ({p.PortName} @ {p.BaudRate} {p.FramingSummary})";
            PreviewLines.Add(new PreviewTerminalLine(ts, $"[{name}]", sample, p.ColorHex));
        }
    }

    private static string SuggestDefaultName(SerialDeviceInfo device, DeviceIdentity identity)
    {
        if (!string.IsNullOrWhiteSpace(identity.ChipFamily) &&
            !identity.ChipFamily.Equals("Serial Device", StringComparison.OrdinalIgnoreCase))
        {
            return $"{identity.ChipFamily} ({device.PortName})";
        }

        return device.PortName;
    }
}
