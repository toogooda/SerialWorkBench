using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialWorkBench.Core.Identity;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Persistence;
using SerialWorkBench.Hardware.Discovery;

namespace SerialWorkBench.App.ViewModels;

public sealed record PreviewTerminalLine(string Timestamp, string PortLabel, string Message, string ColorHex);

public sealed partial class MainViewModel : ObservableObject
{
    private readonly ISerialPortEnumerator _enumerator;
    private readonly IDeviceProfileStore _profileStore;
    private readonly Dictionary<string, DeviceProfile> _profilesById;

    public event Action<PortItemViewModel>? OpenPortSettingsRequested;

    public ObservableCollection<PortItemViewModel> Ports { get; } = [];
    public ObservableCollection<PreviewTerminalLine> PreviewLines { get; } = [];

    [ObservableProperty]
    private string _statusMessage = "Ready";

    [ObservableProperty]
    private string _hotPlugStatus = "Hot-plug active";

    [ObservableProperty]
    private bool _autoScrollEnabled = true;

    public int DetectedPortCount => Ports.Count;
    public int ActivePortCount => Ports.Count(p => p.IsEnabled);
    public bool HasActivePorts => ActivePortCount > 0;
    public bool HasNoPorts => Ports.Count == 0;
    public string ProfileStorePath => _profileStore.FilePath;

    public MainViewModel(ISerialPortEnumerator enumerator, IDeviceProfileStore profileStore)
    {
        _enumerator = enumerator;
        _profileStore = profileStore;
        _profilesById = new Dictionary<string, DeviceProfile>(_profileStore.LoadAll(), StringComparer.OrdinalIgnoreCase);

        RefreshPorts();
    }

    [RelayCommand]
    public void RefreshPorts()
    {
        var detected = _enumerator.EnumeratePorts();
        var existingById = Ports.ToDictionary(p => p.StableId, StringComparer.OrdinalIgnoreCase);
        var updatedList = new List<PortItemViewModel>(detected.Count);
        var anyNewProfileCreated = false;

        foreach (var device in detected)
        {
            var identity = DeviceIdentityResolver.Resolve(device);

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

        // Synchronize ObservableCollection in order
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
        StatusMessage = $"Detected {Ports.Count} COM port(s) • {ActivePortCount} active";
    }

    [RelayCommand]
    private void OpenFilterSettingsPlaceholder()
    {
        StatusMessage = "Interactive Device Filter window is scheduled for Phase 2.";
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

    private void UpdateCountersAndPreview()
    {
        OnPropertyChanged(nameof(DetectedPortCount));
        OnPropertyChanged(nameof(ActivePortCount));
        OnPropertyChanged(nameof(HasActivePorts));
        OnPropertyChanged(nameof(HasNoPorts));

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
