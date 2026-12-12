using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Hardware.Serial;

namespace SerialWorkBench.App.ViewModels;

public sealed partial class PortItemViewModel : ObservableObject
{
    private readonly Action<PortItemViewModel> _onChanged;
    private readonly Action<PortItemViewModel> _onOpenSettings;
    private bool _suppressChangeNotification;

    public string StableId { get; }
    public SerialDeviceInfo DeviceInfo { get; private set; }
    public DeviceIdentity Identity { get; private set; }

    public IReadOnlyList<int> StandardBaudRates => SerialPortSettings.StandardBaudRates;
    public IReadOnlyList<NamedPortColor> ColorPresets => PortColorPalette.Presets;

    [ObservableProperty]
    private string _portName;

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private string _colorHex;

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private int _baudRate;

    [ObservableProperty]
    private string _baudRateText;

    [ObservableProperty]
    private SerialPortSettings _settings;

    [ObservableProperty]
    private bool _isColorPickerOpen;

    [ObservableProperty]
    private string _customHexInput;

    [ObservableProperty]
    private string? _customHexError;

    [ObservableProperty]
    private SerialConnectionState _connectionState = SerialConnectionState.Disconnected;

    [ObservableProperty]
    private string? _connectionError;

    public string ChipFamily => Identity.ChipFamily;
    public string FramingSummary => Settings.FormatCompactSummary();
    public string StatusLabel => IsEnabled ? "ON" : "OFF";
    public string TierBadge => $"T{(int)Identity.Tier}";
    public bool IsConnected => ConnectionState == SerialConnectionState.Connected;
    public bool HasConnectionError => ConnectionState == SerialConnectionState.Error && !string.IsNullOrWhiteSpace(ConnectionError);

    public string HardwareTooltip =>
        $"{DeviceInfo.FriendlyName}\n" +
        $"Chip: {Identity.ChipFamily}\n" +
        $"VID:PID: {(Identity.Vid is not null && Identity.Pid is not null ? $"{Identity.Vid}:{Identity.Pid}" : "N/A")}\n" +
        $"Identity: {Identity.Summary}\n" +
        $"Framing: {BaudRate} {Settings.FormatCompactSummary()} | Flow: {Settings.Handshake}\n" +
        $"DTR: {(Settings.DtrEnable ? "On" : "Off")} | RTS: {(Settings.RtsEnable ? "On" : "Off")} | Auto-Reconnect: {(Settings.AutoReconnect ? "On" : "Off")}\n" +
        $"State: {ConnectionState}{(HasConnectionError ? $" ({ConnectionError})" : string.Empty)}\n" +
        $"USB Path: {DeviceInfo.LocationPath ?? "(none)"}";

    public PortItemViewModel(
        SerialDeviceInfo deviceInfo,
        DeviceIdentity identity,
        DeviceProfile profile,
        Action<PortItemViewModel> onChanged,
        Action<PortItemViewModel> onOpenSettings)
    {
        DeviceInfo = deviceInfo;
        Identity = identity;
        StableId = identity.StableId;
        _onChanged = onChanged;
        _onOpenSettings = onOpenSettings;

        _suppressChangeNotification = true;
        _portName = deviceInfo.PortName;
        _displayName = profile.DisplayName;
        _colorHex = PortColorPalette.NormalizeHexColor(profile.ColorHex) ?? PortColorPalette.DefaultColorHex;
        _customHexInput = _colorHex;
        _isEnabled = profile.IsEnabled;
        _settings = profile.Settings;
        _baudRate = profile.Settings.BaudRate;
        _baudRateText = profile.Settings.BaudRate.ToString();
        _suppressChangeNotification = false;
    }

    public void UpdateHardwareSnapshot(SerialDeviceInfo deviceInfo, DeviceIdentity identity)
    {
        DeviceInfo = deviceInfo;
        Identity = identity;
        PortName = deviceInfo.PortName;
        OnPropertyChanged(nameof(ChipFamily));
        OnPropertyChanged(nameof(TierBadge));
        OnPropertyChanged(nameof(HardwareTooltip));
    }

    public void SetConnectionState(SerialConnectionState state, string? errorOrMessage = null)
    {
        ConnectionState = state;
        ConnectionError = state == SerialConnectionState.Error ? errorOrMessage : null;
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(HasConnectionError));
        OnPropertyChanged(nameof(HardwareTooltip));
    }

    public void SetEnabledSilently(bool enabled)
    {
        _suppressChangeNotification = true;
        IsEnabled = enabled;
        _suppressChangeNotification = false;
        OnPropertyChanged(nameof(StatusLabel));
    }

    public void ApplySettings(SerialPortSettings newSettings)
    {
        _suppressChangeNotification = true;
        Settings = newSettings;
        BaudRate = newSettings.BaudRate;
        BaudRateText = newSettings.BaudRate.ToString();
        _suppressChangeNotification = false;

        OnPropertyChanged(nameof(FramingSummary));
        OnPropertyChanged(nameof(HardwareTooltip));
        _onChanged(this);
    }

    public DeviceProfile ToProfile() => new()
    {
        StableId = StableId,
        DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? PortName : DisplayName.Trim(),
        ColorHex = ColorHex,
        Settings = Settings with { BaudRate = BaudRate },
        IsEnabled = IsEnabled,
        IdentityTier = Identity.Tier,
        ChipFamily = Identity.ChipFamily,
        LastKnownPortName = PortName,
        LastSeenUtc = DateTimeOffset.UtcNow
    };

    [RelayCommand]
    private void ToggleColorPicker()
    {
        CustomHexInput = ColorHex;
        CustomHexError = null;
        IsColorPickerOpen = !IsColorPickerOpen;
    }

    [RelayCommand]
    private void SelectPresetColor(string? hex)
    {
        var normalized = PortColorPalette.NormalizeHexColor(hex);
        if (normalized is null)
        {
            return;
        }

        ColorHex = normalized;
        CustomHexInput = normalized;
        CustomHexError = null;
        IsColorPickerOpen = false;
    }

    [RelayCommand]
    private void ApplyCustomHex()
    {
        var normalized = PortColorPalette.NormalizeHexColor(CustomHexInput);
        if (normalized is null)
        {
            CustomHexError = "Use 6-digit hex, e.g. #60A5FA";
            return;
        }

        ColorHex = normalized;
        CustomHexInput = normalized;
        CustomHexError = null;
        IsColorPickerOpen = false;
    }

    [RelayCommand]
    private void OpenSettings() => _onOpenSettings(this);

    partial void OnDisplayNameChanged(string value) => NotifyIfReady();

    partial void OnColorHexChanged(string value) => NotifyIfReady();

    partial void OnIsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusLabel));
        NotifyIfReady();
    }

    partial void OnBaudRateChanged(int value)
    {
        if (value <= 0)
        {
            return;
        }

        if (Settings.BaudRate != value)
        {
            Settings = Settings with { BaudRate = value };
        }

        if (BaudRateText != value.ToString())
        {
            BaudRateText = value.ToString();
        }

        OnPropertyChanged(nameof(HardwareTooltip));
        NotifyIfReady();
    }

    partial void OnBaudRateTextChanged(string value)
    {
        if (int.TryParse(value?.Trim(), out var parsed) && parsed is >= 300 and <= 12_000_000)
        {
            if (BaudRate != parsed)
            {
                BaudRate = parsed;
            }
        }
    }

    private void NotifyIfReady()
    {
        if (!_suppressChangeNotification)
        {
            _onChanged(this);
        }
    }
}
