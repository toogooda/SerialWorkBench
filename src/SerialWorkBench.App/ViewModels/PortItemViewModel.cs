using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Hardware.Serial;

namespace SerialWorkBench.App.ViewModels;

public sealed partial class PortItemViewModel : ObservableObject
{
    private readonly Action<PortItemViewModel> _onChanged;
    private readonly Action<PortItemViewModel> _onOpenSettings;
    private readonly Action<PortItemViewModel> _onForget;
    private bool _suppressChangeNotification;

    public string StableId { get; }
    public SerialDeviceInfo? DeviceInfo { get; private set; }
    public DeviceIdentity Identity { get; private set; }

    public IReadOnlyList<int> StandardBaudRates => SerialPortSettings.StandardBaudRates;
    public IReadOnlyList<NamedPortColor> ColorPresets => PortColorPalette.Presets;

    [ObservableProperty]
    private bool _isPresent;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private bool _isFlashingPaused;

    [ObservableProperty]
    private string? _flashingSource;

    [ObservableProperty]
    private bool _isRetryingConnect;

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

    [ObservableProperty]
    private bool _isVisuallyMuted;

    public string MuteTooltip => IsVisuallyMuted
        ? "Port lines are hidden from view (click to show; Ctrl+Click to Solo)"
        : "Hide this port's lines without disconnecting (Ctrl+Click to Solo)";

    public string ChipFamily => Identity.ChipFamily;
    public string FramingSummary => Settings.FormatCompactSummary();
    public string StatusLabel => IsEnabled ? "ON" : "OFF";
    public string TierBadge => $"T{(int)Identity.Tier}";

    public string PortBadgeText => IsPresent
        ? PortName
        : (string.IsNullOrWhiteSpace(PortName) ? "Offline" : $"was {PortName}");

    public bool IsConnected => IsPresent && !IsPaused && !IsFlashingPaused && ConnectionState == SerialConnectionState.Connected;
    public bool IsPausedBadgeVisible => IsPaused && IsEnabled;
    public bool IsFlashingBadgeVisible => !IsPaused && IsFlashingPaused && IsEnabled;
    public bool IsWaitingBadgeVisible => !IsPaused && !IsFlashingPaused && IsEnabled && Settings.AutoReconnect && (!IsPresent || IsRetryingConnect) && !IsConnected;
    public bool IsOfflineBadgeVisible => !IsPresent && !IsWaitingBadgeVisible && !IsPausedBadgeVisible && !IsFlashingBadgeVisible;
    public bool CanForget => !IsPresent;
    public bool HasConnectionError => !IsPaused && !IsFlashingPaused && !IsWaitingBadgeVisible && ConnectionState == SerialConnectionState.Error && !string.IsNullOrWhiteSpace(ConnectionError);
    public double CardContentOpacity => IsPresent ? 1.0 : 0.62;

    public string HardwareTooltip
    {
        get
        {
            var friendly = DeviceInfo?.FriendlyName ?? $"{DisplayName} ({PortBadgeText})";
            var vidPid = Identity.Vid is not null && Identity.Pid is not null ? $"{Identity.Vid}:{Identity.Pid}" : "N/A";
            var stateText = IsPausedBadgeVisible
                ? "Paused (released for flashing)"
                : IsFlashingBadgeVisible
                    ? $"Flashing (auto-released for {FlashingSource ?? "uploader"})"
                    : IsWaitingBadgeVisible
                        ? (IsPresent ? $"Reconnecting on {PortName}..." : "Unplugged — waiting to auto-reconnect")
                        : !IsPresent
                            ? "Offline (unplugged)"
                            : $"{ConnectionState}{(HasConnectionError ? $" ({ConnectionError})" : string.Empty)}";

            return
                $"{friendly}\n" +
                $"Chip: {Identity.ChipFamily}\n" +
                $"VID:PID: {vidPid}\n" +
                $"Identity: {Identity.Summary}\n" +
                $"Framing: {BaudRate} {Settings.FormatCompactSummary()} | Flow: {Settings.Handshake}\n" +
                $"DTR: {(Settings.DtrEnable ? "On" : "Off")} | RTS: {(Settings.RtsEnable ? "On" : "Off")} | Auto-Reconnect: {(Settings.AutoReconnect ? "On" : "Off")}\n" +
                $"State: {stateText}\n" +
                $"USB Path: {DeviceInfo?.LocationPath ?? "(none)"}";
        }
    }

    /// <summary>
    /// Creates a ViewModel for an online (currently plugged-in) serial device.
    /// </summary>
    public PortItemViewModel(
        SerialDeviceInfo deviceInfo,
        DeviceIdentity identity,
        DeviceProfile profile,
        Action<PortItemViewModel> onChanged,
        Action<PortItemViewModel> onOpenSettings,
        Action<PortItemViewModel> onForget)
    {
        DeviceInfo = deviceInfo;
        Identity = identity;
        StableId = identity.StableId;
        _onChanged = onChanged;
        _onOpenSettings = onOpenSettings;
        _onForget = onForget;

        _suppressChangeNotification = true;
        _isPresent = true;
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

    /// <summary>
    /// Creates a ViewModel for a remembered offline (currently unplugged) device profile.
    /// </summary>
    public static PortItemViewModel CreateOffline(
        DeviceProfile profile,
        Action<PortItemViewModel> onChanged,
        Action<PortItemViewModel> onOpenSettings,
        Action<PortItemViewModel> onForget)
    {
        var offlineIdentity = new DeviceIdentity
        {
            StableId = profile.StableId,
            Tier = profile.IdentityTier,
            Vid = profile.Vid,
            Pid = profile.Pid,
            ChipFamily = string.IsNullOrWhiteSpace(profile.ChipFamily) ? "Serial Device" : profile.ChipFamily,
            Summary = $"Tier {(int)profile.IdentityTier} (Remembered profile)"
        };

        var vm = new PortItemViewModel(offlineIdentity, profile, onChanged, onOpenSettings, onForget);
        return vm;
    }

    private PortItemViewModel(
        DeviceIdentity offlineIdentity,
        DeviceProfile profile,
        Action<PortItemViewModel> onChanged,
        Action<PortItemViewModel> onOpenSettings,
        Action<PortItemViewModel> onForget)
    {
        DeviceInfo = null;
        Identity = offlineIdentity;
        StableId = profile.StableId;
        _onChanged = onChanged;
        _onOpenSettings = onOpenSettings;
        _onForget = onForget;

        _suppressChangeNotification = true;
        _isPresent = false;
        _portName = profile.LastKnownPortName ?? string.Empty;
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
        IsPresent = true;
        PortName = deviceInfo.PortName;
        NotifyVisualStatusProperties();
    }

    public void MarkOffline()
    {
        IsPresent = false;
        IsRetryingConnect = false;
        ConnectionState = SerialConnectionState.Disconnected;
        ConnectionError = null;
        NotifyVisualStatusProperties();
    }

    public void SetPaused(bool paused)
    {
        if (IsPaused == paused)
        {
            return;
        }

        IsPaused = paused;
        if (paused)
        {
            IsRetryingConnect = false;
            ConnectionState = SerialConnectionState.Disconnected;
            ConnectionError = null;
        }

        NotifyVisualStatusProperties();
    }

    public void SetFlashingPaused(bool flashing, string? source = null)
    {
        if (IsFlashingPaused == flashing && string.Equals(FlashingSource, source, StringComparison.Ordinal))
        {
            return;
        }

        IsFlashingPaused = flashing;
        FlashingSource = flashing ? source : null;
        if (flashing)
        {
            IsRetryingConnect = false;
            ConnectionState = SerialConnectionState.Disconnected;
            ConnectionError = null;
        }

        NotifyVisualStatusProperties();
    }

    public void SetRetrying(bool retrying, string? transientError = null)
    {
        IsRetryingConnect = retrying;
        if (retrying)
        {
            ConnectionState = SerialConnectionState.Error;
            ConnectionError = transientError;
        }

        NotifyVisualStatusProperties();
    }

    public void SetConnectionState(SerialConnectionState state, string? errorOrMessage = null)
    {
        ConnectionState = state;
        ConnectionError = state == SerialConnectionState.Error ? errorOrMessage : null;
        if (state == SerialConnectionState.Connected)
        {
            IsRetryingConnect = false;
        }

        NotifyVisualStatusProperties();
    }

    public void ApplyAdoptedProfile(DeviceProfile adopted)
    {
        _suppressChangeNotification = true;
        DisplayName = adopted.DisplayName;
        ColorHex = PortColorPalette.NormalizeHexColor(adopted.ColorHex) ?? PortColorPalette.DefaultColorHex;
        CustomHexInput = ColorHex;
        Settings = adopted.Settings;
        BaudRate = adopted.Settings.BaudRate;
        BaudRateText = adopted.Settings.BaudRate.ToString();
        IsEnabled = adopted.IsEnabled;
        _suppressChangeNotification = false;

        NotifyVisualStatusProperties();
        _onChanged(this);
    }

    public void ApplySettings(SerialPortSettings newSettings)
    {
        _suppressChangeNotification = true;
        Settings = newSettings;
        BaudRate = newSettings.BaudRate;
        BaudRateText = newSettings.BaudRate.ToString();
        _suppressChangeNotification = false;

        NotifyVisualStatusProperties();
        _onChanged(this);
    }

    public DeviceProfile ToProfile() => new()
    {
        StableId = StableId,
        DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? (string.IsNullOrWhiteSpace(PortName) ? "Serial Device" : PortName) : DisplayName.Trim(),
        ColorHex = ColorHex,
        Settings = Settings with { BaudRate = BaudRate },
        IsEnabled = IsEnabled,
        IdentityTier = Identity.Tier,
        ChipFamily = Identity.ChipFamily,
        Vid = Identity.Vid,
        Pid = Identity.Pid,
        LastKnownPortName = string.IsNullOrWhiteSpace(PortName) ? null : PortName,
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

    [RelayCommand]
    private void Forget() => _onForget(this);

    partial void OnDisplayNameChanged(string value) => NotifyIfReady();

    partial void OnColorHexChanged(string value) => NotifyIfReady();

    partial void OnIsEnabledChanged(bool value)
    {
        if (!value)
        {
            IsRetryingConnect = false;
        }

        NotifyVisualStatusProperties();
        NotifyIfReady();
    }

    partial void OnIsVisuallyMutedChanged(bool value)
    {
        OnPropertyChanged(nameof(MuteTooltip));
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

    private void NotifyVisualStatusProperties()
    {
        OnPropertyChanged(nameof(ChipFamily));
        OnPropertyChanged(nameof(TierBadge));
        OnPropertyChanged(nameof(FramingSummary));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(PortBadgeText));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsPausedBadgeVisible));
        OnPropertyChanged(nameof(IsFlashingBadgeVisible));
        OnPropertyChanged(nameof(IsWaitingBadgeVisible));
        OnPropertyChanged(nameof(IsOfflineBadgeVisible));
        OnPropertyChanged(nameof(CanForget));
        OnPropertyChanged(nameof(HasConnectionError));
        OnPropertyChanged(nameof(CardContentOpacity));
        OnPropertyChanged(nameof(HardwareTooltip));
    }

    private void NotifyIfReady()
    {
        if (!_suppressChangeNotification)
        {
            _onChanged(this);
        }
    }
}
