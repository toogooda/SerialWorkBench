using CommunityToolkit.Mvvm.ComponentModel;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.App.ViewModels;

public sealed record OfflineProfileOption(string StableId, string Label, DeviceProfile Profile)
{
    public override string ToString() => Label;
}

public sealed partial class PortSettingsViewModel : ObservableObject
{
    public string WindowTitle { get; }
    public string DeviceSubtitle { get; }

    public IReadOnlyList<int> DataBitsOptions => SerialPortSettings.StandardDataBits;
    public IReadOnlyList<SerialParity> ParityOptions { get; } = Enum.GetValues<SerialParity>();
    public IReadOnlyList<SerialStopBits> StopBitsOptions { get; } = Enum.GetValues<SerialStopBits>();
    public IReadOnlyList<SerialHandshake> HandshakeOptions { get; } = Enum.GetValues<SerialHandshake>();
    public IReadOnlyList<SerialLineEndingMode> LineEndingOptions { get; } = Enum.GetValues<SerialLineEndingMode>();

    public IReadOnlyList<OfflineProfileOption> CompatibleOfflineProfiles { get; }
    public bool HasCompatibleOfflineProfiles => CompatibleOfflineProfiles.Count > 0;

    [ObservableProperty]
    private OfflineProfileOption? _selectedOfflineProfile;

    public DeviceProfile? AdoptedOfflineProfile { get; private set; }

    [ObservableProperty]
    private int _baudRate;

    [ObservableProperty]
    private int _dataBits;

    [ObservableProperty]
    private SerialParity _parity;

    [ObservableProperty]
    private SerialStopBits _stopBits;

    [ObservableProperty]
    private SerialHandshake _handshake;

    [ObservableProperty]
    private bool _dtrEnable;

    [ObservableProperty]
    private bool _rtsEnable;

    [ObservableProperty]
    private SerialLineEndingMode _lineEndingMode;

    [ObservableProperty]
    private bool _autoReconnect;

    public PortSettingsViewModel(
        PortItemViewModel port,
        IReadOnlyList<DeviceProfile>? compatibleOfflineProfiles = null)
    {
        WindowTitle = $"Serial Settings — {port.DisplayName} ({port.PortBadgeText})";
        DeviceSubtitle = $"{port.ChipFamily} • {port.Identity.Summary}";

        CompatibleOfflineProfiles = (compatibleOfflineProfiles ?? [])
            .Select(p => new OfflineProfileOption(
                p.StableId,
                $"{p.DisplayName} (was {p.LastKnownPortName ?? "unknown"} • {p.Settings.BaudRate} {p.Settings.FormatCompactSummary()})",
                p))
            .ToList();
        _selectedOfflineProfile = CompatibleOfflineProfiles.FirstOrDefault();

        var s = port.Settings;
        _baudRate = port.BaudRate;
        _dataBits = s.DataBits;
        _parity = s.Parity;
        _stopBits = s.StopBits;
        _handshake = s.Handshake;
        _dtrEnable = s.DtrEnable;
        _rtsEnable = s.RtsEnable;
        _lineEndingMode = s.LineEndingMode;
        _autoReconnect = s.AutoReconnect;
    }

    public bool TryMarkAdoptSelectedProfile()
    {
        if (SelectedOfflineProfile is null)
        {
            return false;
        }

        AdoptedOfflineProfile = SelectedOfflineProfile.Profile;
        return true;
    }

    public SerialPortSettings BuildSettings() => new()
    {
        BaudRate = BaudRate is >= 300 and <= 12_000_000 ? BaudRate : 115200,
        DataBits = DataBits is >= 5 and <= 8 ? DataBits : 8,
        Parity = Parity,
        StopBits = StopBits,
        Handshake = Handshake,
        DtrEnable = DtrEnable,
        RtsEnable = RtsEnable,
        LineEndingMode = LineEndingMode,
        AutoReconnect = AutoReconnect
    };
}
