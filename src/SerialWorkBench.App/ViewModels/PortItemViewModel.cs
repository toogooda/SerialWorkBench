using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Serial;
using SerialWorkBench.Hardware.Serial;

namespace SerialWorkBench.App.ViewModels;

public sealed partial class PortItemViewModel : ObservableObject
{
    public const string AutoBaudOption = "Auto";

    private static readonly IReadOnlyList<string> SharedBaudRateOptions =
        [AutoBaudOption, .. SerialPortSettings.StandardBaudRates.Select(b => b.ToString())];

    private readonly Action<PortItemViewModel> _onChanged;
    private readonly Action<PortItemViewModel> _onOpenSettings;
    private readonly Action<PortItemViewModel> _onForget;
    private bool _suppressChangeNotification;

    public string StableId { get; }
    public SerialDeviceInfo? DeviceInfo { get; private set; }
    public DeviceIdentity Identity { get; private set; }

    public IReadOnlyList<string> BaudRateOptions => SharedBaudRateOptions;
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
    private bool _isAutoBaudPending;

    [ObservableProperty]
    private AutoBaudState _autoBaudState = AutoBaudState.Locked;

    [ObservableProperty]
    private int? _autoBaudProbingRate;

    [ObservableProperty]
    private string? _selectedBaudOption;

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
    public bool IsAutoBaudBadgeVisible => IsConnected && IsAutoBaudPending;
    public bool IsLiveBadgeVisible => IsConnected && !IsAutoBaudPending;
    public bool IsPausedBadgeVisible => IsPaused && IsEnabled;
    public bool IsFlashingBadgeVisible => !IsPaused && IsFlashingPaused && IsEnabled;
    public bool IsWaitingBadgeVisible => !IsPaused && !IsFlashingPaused && IsEnabled && Settings.AutoReconnect && (!IsPresent || IsRetryingConnect) && !IsConnected;
    public bool IsOfflineBadgeVisible => !IsPresent && !IsWaitingBadgeVisible && !IsPausedBadgeVisible && !IsFlashingBadgeVisible;
    public bool CanForget => !IsPresent;
    public bool HasConnectionError => !IsPaused && !IsFlashingPaused && !IsWaitingBadgeVisible && ConnectionState == SerialConnectionState.Error && !string.IsNullOrWhiteSpace(ConnectionError);
    public double CardContentOpacity => IsPresent ? 1.0 : 0.62;

    public string AutoBaudBadgeText => AutoBaudState == AutoBaudState.Verifying
        ? "VERIFY"
        : "AUTO";

    public string HardwareTooltip
    {
        get
        {
            var friendly = DeviceInfo?.FriendlyName ?? $"{DisplayName} ({PortBadgeText})";
            var vidPid = Identity.Vid is not null && Identity.Pid is not null ? $"{Identity.Vid}:{Identity.Pid}" : "N/A";
            var framingBaud = IsAutoBaudPending
                ? (AutoBaudProbingRate.HasValue ? $"Auto ({AutoBaudProbingRate.Value})" : "Auto")
                : BaudRate.ToString();

            var stateText = IsPausedBadgeVisible
                ? "Paused (released for flashing)"
                : IsFlashingBadgeVisible
                    ? $"Flashing (auto-released for {FlashingSource ?? "uploader"})"
                    : IsAutoBaudBadgeVisible
                        ? (AutoBaudState == AutoBaudState.Verifying
                            ? $"Verifying {AutoBaudProbingRate ?? BaudRate} bps (3s sanity check)..."
                            : $"Auto-baud probing {AutoBaudProbingRate ?? 115200} bps...")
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
                $"Framing: {framingBaud} {Settings.FormatCompactSummary()} | Flow: {Settings.Handshake}\n" +
                $"DTR: {(Settings.DtrEnable ? "On" : "Off")} | RTS: {(Settings.RtsEnable ? "On" : "Off")} | Auto-Reconnect: {(Settings.AutoReconnect ? "On" : "Off")}\n" +
                $"State: {stateText}\n" +
                $"USB Path: {DeviceInfo?.LocationPath ?? "(none)"}";
        }
    }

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
        _isAutoBaudPending = profile.Settings.AutoBaudPending;
        _autoBaudState = _isAutoBaudPending ? AutoBaudState.Probing : AutoBaudState.Locked;
        _baudRateText = _isAutoBaudPending ? AutoBaudOption : _baudRate.ToString();
        _selectedBaudOption = SharedBaudRateOptions.Contains(_baudRateText) ? _baudRateText : null;
        _suppressChangeNotification = false;
    }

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

        return new PortItemViewModel(offlineIdentity, profile, onChanged, onOpenSettings, onForget);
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
        _isAutoBaudPending = profile.Settings.AutoBaudPending;
        _autoBaudState = _isAutoBaudPending ? AutoBaudState.Probing : AutoBaudState.Locked;
        _baudRateText = _isAutoBaudPending ? AutoBaudOption : _baudRate.ToString();
        _selectedBaudOption = SharedBaudRateOptions.Contains(_baudRateText) ? _baudRateText : null;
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

    public void SetAutoBaudProgress(AutoBaudState state, int? probingRate)
    {
        AutoBaudState = state;
        AutoBaudProbingRate = probingRate;
        NotifyVisualStatusProperties();
    }

    /// <summary>
    /// Finalizes auto-baud detection after the 3-second sanity check passes (or reverts on exhaustion),
    /// replacing 'Auto' in the dropdown with the confirmed baud rate without re-triggering a port reconnect.
    /// </summary>
    public void CompleteAutoBaud(int resolvedBaudRate)
    {
        _suppressChangeNotification = true;
        IsAutoBaudPending = false;
        AutoBaudState = AutoBaudState.Locked;
        AutoBaudProbingRate = null;
        BaudRate = resolvedBaudRate;
        Settings = Settings with { BaudRate = resolvedBaudRate, AutoBaudPending = false };
        var text = resolvedBaudRate.ToString();
        BaudRateText = text;
        SelectedBaudOption = SharedBaudRateOptions.Contains(text) ? text : null;
        _suppressChangeNotification = false;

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
        IsAutoBaudPending = adopted.Settings.AutoBaudPending;
        AutoBaudState = IsAutoBaudPending ? AutoBaudState.Probing : AutoBaudState.Locked;
        BaudRateText = IsAutoBaudPending ? AutoBaudOption : BaudRate.ToString();
        SelectedBaudOption = SharedBaudRateOptions.Contains(BaudRateText) ? BaudRateText : null;
        IsEnabled = adopted.IsEnabled;
        _suppressChangeNotification = false;

        NotifyVisualStatusProperties();
        _onChanged(this);
    }

    public void ApplySettings(SerialPortSettings newSettings)
    {
        _suppressChangeNotification = true;
        Settings = newSettings with { AutoBaudPending = IsAutoBaudPending };
        BaudRate = newSettings.BaudRate;
        if (!IsAutoBaudPending)
        {
            BaudRateText = newSettings.BaudRate.ToString();
            SelectedBaudOption = SharedBaudRateOptions.Contains(BaudRateText) ? BaudRateText : null;
        }
        _suppressChangeNotification = false;

        NotifyVisualStatusProperties();
        _onChanged(this);
    }

    public DeviceProfile ToProfile() => new()
    {
        StableId = StableId,
        DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? (string.IsNullOrWhiteSpace(PortName) ? "Serial Device" : PortName) : DisplayName.Trim(),
        ColorHex = ColorHex,
        Settings = Settings with { BaudRate = BaudRate, AutoBaudPending = IsAutoBaudPending },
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

    partial void OnSelectedBaudOptionChanged(string? value)
    {
        if (_suppressChangeNotification || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        ApplyUserBaudSelection(value);
    }

    partial void OnBaudRateTextChanged(string value)
    {
        if (_suppressChangeNotification || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        ApplyUserBaudSelection(value);
    }

    private void ApplyUserBaudSelection(string rawInput)
    {
        var trimmed = rawInput.Trim();

        if (trimmed.Equals(AutoBaudOption, StringComparison.OrdinalIgnoreCase))
        {
            if (IsAutoBaudPending && BaudRateText == AutoBaudOption)
            {
                return;
            }

            _suppressChangeNotification = true;
            IsAutoBaudPending = true;
            AutoBaudState = AutoBaudState.Probing;
            AutoBaudProbingRate = null;
            Settings = Settings with { AutoBaudPending = true };
            BaudRateText = AutoBaudOption;
            SelectedBaudOption = AutoBaudOption;
            _suppressChangeNotification = false;

            NotifyVisualStatusProperties();
            _onChanged(this);
            return;
        }

        if (int.TryParse(trimmed, out var parsed) && parsed is >= 300 and <= 12_000_000)
        {
            if (!IsAutoBaudPending && BaudRate == parsed)
            {
                return;
            }

            _suppressChangeNotification = true;
            IsAutoBaudPending = false;
            AutoBaudState = AutoBaudState.Locked;
            AutoBaudProbingRate = null;
            BaudRate = parsed;
            Settings = Settings with { BaudRate = parsed, AutoBaudPending = false };
            var canonical = parsed.ToString();
            BaudRateText = canonical;
            SelectedBaudOption = SharedBaudRateOptions.Contains(canonical) ? canonical : null;
            _suppressChangeNotification = false;

            NotifyVisualStatusProperties();
            _onChanged(this);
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
        OnPropertyChanged(nameof(IsAutoBaudBadgeVisible));
        OnPropertyChanged(nameof(IsLiveBadgeVisible));
        OnPropertyChanged(nameof(AutoBaudBadgeText));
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
