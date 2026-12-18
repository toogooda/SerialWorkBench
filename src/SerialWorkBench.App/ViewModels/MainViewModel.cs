using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialWorkBench.Core.Filtering;
using SerialWorkBench.Core.Flashing;
using SerialWorkBench.Core.Identity;
using SerialWorkBench.Core.Mcp;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Persistence;
using SerialWorkBench.Core.Serial;
using SerialWorkBench.Core.Terminal;
using SerialWorkBench.Hardware.Discovery;
using SerialWorkBench.Hardware.Flashing;
using SerialWorkBench.Hardware.Serial;

namespace SerialWorkBench.App.ViewModels;

public sealed record DetectedSerialDevice(SerialDeviceInfo DeviceInfo, DeviceIdentity Identity);

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly ISerialPortEnumerator _enumerator;
    private readonly IDeviceProfileStore _profileStore;
    private readonly IFilterConfigStore _filterStore;
    private readonly IAppSettingsStore _appSettingsStore;
    private readonly ISerialSessionManager _sessionManager;
    private readonly InterleavedTerminalEngine _terminalEngine;
    private readonly DailyRollingSessionLogger _sessionLogger;
    private readonly PortLeaseCoordinator _leaseCoordinator;
    private readonly WindowsFlasherWatcher _flasherWatcher;
    private readonly NamedPipeLeaseServer _namedPipeServer;
    private readonly McpProtocolHandler _mcpProtocolHandler;
    private readonly McpHttpServer _mcpHttpServer;
    private readonly Dictionary<string, DeviceProfile> _profilesById;
    private readonly ConcurrentDictionary<string, PortStreamMetadata> _streamMetadataById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, AutoBaudDetector> _autoBaudDetectors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<long, TerminalLineViewModel> _terminalLinesById = new();
    private readonly Dictionary<string, string> _awaitingReconnectPreviousPort = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _mutedDeviceIds = new(StringComparer.OrdinalIgnoreCase);

    private List<DetectedSerialDevice> _allDetectedDevices = [];
    private AppSettings _appSettings;
    private DateTimeOffset? _lastLineTimestamp;
    private DateTimeOffset _mcpRedHoldUntil = DateTimeOffset.MinValue;
    private int _lastObservedMcpToolCalls;
    private bool _disposed;

    public event Action<PortItemViewModel>? OpenPortSettingsRequested;
    public event Action? OpenFilterSettingsRequested;
    public event Action? OpenMcpSettingsRequested;
    public event Action? ChooseLogFolderRequested;
    public event EventHandler? DetectedDevicesChanged;
    public event EventHandler? TerminalLinesAppended;
    public event EventHandler? BeforeTerminalViewFilterApplied;
    public event EventHandler? AfterTerminalViewFilterApplied;
    public event Action<SerialPortStateChangedEventArgs>? PortStateChangedReceived;
    public event Action? LeasesChangedReceived;
    public event Action? McpStatusChangedReceived;
    public event Action<string, AutoBaudAction, AutoBaudState, int>? AutoBaudProgressReceived;

    private Func<Action, Task>? _uiInvoker;

    public DeviceFilterConfiguration FilterConfiguration { get; private set; }
    public AppSettings AppSettings => _appSettings;
    public IReadOnlyList<DetectedSerialDevice> AllDetectedDevices => _allDetectedDevices;

    public ObservableCollection<PortItemViewModel> Ports { get; } = [];
    public ObservableCollection<TerminalLineViewModel> TerminalLines { get; } = [];
    public ICollectionView FilteredTerminalLines { get; }

    [ObservableProperty]
    private string _statusMessage = "Ready";

    [ObservableProperty]
    private string _hotPlugStatus = "Hot-plug active";

    [ObservableProperty]
    private bool _autoScrollEnabled = true;

    [ObservableProperty]
    private bool _isAllPaused;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private double _terminalFontSize;

    [ObservableProperty]
    private TimestampDisplayMode _timestampMode;

    [ObservableProperty]
    private bool _showSystemMessages;

    [ObservableProperty]
    private bool _autoReleaseOnFlash;

    [ObservableProperty]
    private bool _mcpEnabled;

    [ObservableProperty]
    private int _mcpPort;

    [ObservableProperty]
    private bool _isMcpListening;

    [ObservableProperty]
    private string? _mcpBindError;

    [ObservableProperty]
    private bool _isMcpInUse;

    [ObservableProperty]
    private bool _hasConnectedAiClients;

    [ObservableProperty]
    private string _aiStatusBarText = string.Empty;

    [ObservableProperty]
    private string _aiStatusBarTooltip = string.Empty;

    [ObservableProperty]
    private bool _isLogging;

    [ObservableProperty]
    private string _logDirectory;

    public int DetectedPortCount => Ports.Count(p => p.IsPresent);
    public int OfflinePortCount => Ports.Count(p => !p.IsPresent);
    public int TotalDetectedPortCount => _allDetectedDevices.Count;
    public int HiddenPortCount => Math.Max(0, TotalDetectedPortCount - DetectedPortCount);
    public bool HasHiddenPorts => HiddenPortCount > 0;
    public int ConnectedPortCount => Ports.Count(p => p.IsConnected);
    public int WaitingPortCount => Ports.Count(p => p.IsWaitingBadgeVisible);
    public int TerminalLineCount => TerminalLines.Count;
    public bool HasTerminalLines => TerminalLines.Count > 0;
    public bool HasFilterText => !string.IsNullOrWhiteSpace(FilterText);
    public string ActiveFilterQuery => FilterText?.Trim() ?? string.Empty;
    public bool IsTerminalFiltered => HasFilterText || _mutedDeviceIds.Count > 0 || !ShowSystemMessages;
    public bool HasNoPorts => Ports.Count == 0;

    public string LineCountBadgeText
    {
        get
        {
            if (!IsTerminalFiltered)
            {
                return $"{TerminalLines.Count:N0} / {_terminalEngine.MaxScrollbackLines:N0} lines";
            }

            var visible = CountVisibleLines();
            return $"{visible:N0} / {TerminalLines.Count:N0} lines";
        }
    }

    public string TimestampModeButtonText => TimestampMode switch
    {
        TimestampDisplayMode.DeltaMs => "+Δms",
        TimestampDisplayMode.WallClockAndDelta => "Time+Δ",
        _ => "Time"
    };

    public string TimestampBadgeText => $"Timestamp: {TimestampModeButtonText}";
    public string SystemBadgeText => ShowSystemMessages ? "System" : "System";
    public string AutoFlashTooltip => AutoReleaseOnFlash
        ? "Auto-Flash ON: automatically releases COM ports when PlatformIO, esptool, avrdude, or STM32 UART flashers run (only ticks while a port is LIVE; also accepts \\\\.\\pipe\\SerialWorkBench hooks)"
        : "Auto-Flash OFF: COM ports will stay open during uploads unless manually paused (Named Pipe hooks remain available)";

    public string McpVisualState => !IsMcpListening && !string.IsNullOrWhiteSpace(McpBindError)
        ? "Error"
        : !McpEnabled
            ? "Off"
            : IsMcpInUse
                ? "InUse"
                : "Ready";

    public string McpButtonTooltip
    {
        get
        {
            var endpoint = McpSkillDocument.GetEndpointUrl(McpPort);
            if (!IsMcpListening && !string.IsNullOrWhiteSpace(McpBindError))
            {
                return $"MCP Server warning: {McpBindError}";
            }

            if (!McpEnabled)
            {
                return $"MCP Server OFF (Locked): listening locally at {endpoint} for discovery, but blocking all AI tool calls until you toggle it ON. Click the gear icon for port & setup.";
            }

            if (IsMcpInUse)
            {
                return $"MCP Server IN USE at {endpoint} — an AI agent is actively reading or waiting on your serial stream. Click to turn OFF and cancel active waits.";
            }

            return $"MCP Server ON at {endpoint} — AI agents can read, search, wait on, and manage filtered serial ports. Click to turn OFF.";
        }
    }

    public string LogButtonText => IsLogging ? "Logging" : "Log";
    public string LogTooltip => IsLogging
        ? $"Logging live to {_sessionLogger.CurrentFilePath} (rolls over daily at midnight). Click to stop."
        : $"Start live logging to {LogDirectory} (backfills current lines and rolls over daily at midnight)";

    public string FontSizeLabel => $"{TerminalFontSize:0}pt";
    public string EmptyPortsHeadline => HasHiddenPorts ? "All detected ports are filtered out" : "No COM ports detected";
    public string EmptyPortsSubtitle => HasHiddenPorts
        ? $"{HiddenPortCount} COM device(s) are currently hidden by your Device Filter. Open Device Filter to adjust visibility."
        : "Plug in a USB microcontroller or serial adapter — it will appear here automatically.";
    public string FilterButtonText => HasHiddenPorts
        ? $"Device Filter ({HiddenPortCount} hidden)"
        : "Device Filter";
    public string PauseAllButtonText => IsAllPaused ? "Resume" : "Pause All";
    public string PauseAllTooltip => IsAllPaused
        ? "Resume listening on all enabled COM ports"
        : "Temporarily release all COM ports (useful while flashing firmware in PlatformIO)";
    public string LineGuardLabel => $"Guard: {_terminalEngine.MaxLineLength}";
    public string ProfileStorePath => _profileStore.FilePath;
    public string FilterStorePath => _filterStore.FilePath;
    public string AppVersion { get; }

    public MainViewModel(
        ISerialPortEnumerator enumerator,
        IDeviceProfileStore profileStore,
        IFilterConfigStore filterStore,
        IAppSettingsStore appSettingsStore,
        ISerialSessionManager sessionManager)
    {
        _enumerator = enumerator;
        _profileStore = profileStore;
        _filterStore = filterStore;
        _appSettingsStore = appSettingsStore;
        _sessionManager = sessionManager;

        _appSettings = _appSettingsStore.Load();
        _terminalFontSize = _appSettings.TerminalFontSize;
        _timestampMode = _appSettings.TimestampMode;
        _showSystemMessages = _appSettings.ShowSystemMessages;
        _autoReleaseOnFlash = _appSettings.AutoReleaseOnFlash;
        _mcpEnabled = _appSettings.McpEnabled;
        _mcpPort = _appSettings.McpPort;
        _logDirectory = string.IsNullOrWhiteSpace(_appSettings.LogDirectory)
            ? DailyRollingSessionLogger.GetDefaultLogDirectory()
            : _appSettings.LogDirectory;

        _terminalEngine = new InterleavedTerminalEngine(
            maxLineLength: _appSettings.MaxLineLength,
            maxScrollbackLines: _appSettings.MaxScrollbackLines);

        _sessionLogger = new DailyRollingSessionLogger();
        _terminalEngine.LineCompleted += OnEngineLineCompleted;

        _leaseCoordinator = new PortLeaseCoordinator();
        _leaseCoordinator.LeasesChanged += OnLeasesChanged;
        _flasherWatcher = new WindowsFlasherWatcher(_leaseCoordinator);
        _namedPipeServer = new NamedPipeLeaseServer(_leaseCoordinator, SyncLeasesOnUiAsync);
        _namedPipeServer.Start();

        AppVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.1.0";
        var mcpBridge = new MainViewModelMcpBridge(this, AppVersion);
        _mcpProtocolHandler = new McpProtocolHandler(mcpBridge, initialEnabled: _mcpEnabled);
        _mcpHttpServer = new McpHttpServer(_mcpProtocolHandler, AppVersion);
        _mcpHttpServer.StatusChanged += OnMcpStatusChanged;
        _mcpHttpServer.StartOrRebind(_mcpPort);

        FilteredTerminalLines = CollectionViewSource.GetDefaultView(TerminalLines);
        ApplyTerminalViewFilter();

        _profilesById = new Dictionary<string, DeviceProfile>(_profileStore.LoadAll(), StringComparer.OrdinalIgnoreCase);
        FilterConfiguration = _filterStore.Load();

        _sessionManager.DataReceived += OnSerialDataReceived;
        _sessionManager.StateChanged += OnSerialStateChanged;
        _sessionManager.FramingErrorReceived += OnSerialFramingError;

        RefreshPorts();
        RefreshMcpStateOnUi();
        if (!IsMcpListening && !string.IsNullOrWhiteSpace(McpBindError))
        {
            AppendSystemMessage($"MCP Server: {McpBindError}");
        }
    }

    /// <summary>
    /// Supplies a UI-thread dispatcher callback so Named Pipe RELEASE commands wait synchronously
    /// until the COM port handle is actually closed before replying OK.
    /// </summary>
    public void AttachUiInvoker(Func<Action, Task> uiInvoker)
    {
        _uiInvoker = uiInvoker;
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

    public void SetLogDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        var wasLogging = IsLogging;
        if (wasLogging)
        {
            StopLoggingInternal();
        }

        LogDirectory = directory.Trim();
        _appSettings = (_appSettings with { LogDirectory = LogDirectory }).Sanitize();
        PersistAppSettings();
        OnPropertyChanged(nameof(LogTooltip));

        if (wasLogging)
        {
            StartLoggingInternal();
        }
        else
        {
            StatusMessage = $"Log folder set to {LogDirectory}";
        }
    }

    public void TogglePortVisualMute(PortItemViewModel port, bool soloRequested)
    {
        if (soloRequested)
        {
            var others = Ports.Where(p => !p.StableId.Equals(port.StableId, StringComparison.OrdinalIgnoreCase)).ToList();
            var alreadySoloed = !port.IsVisuallyMuted && others.Count > 0 && others.All(p => p.IsVisuallyMuted);

            if (alreadySoloed)
            {
                _mutedDeviceIds.Clear();
                foreach (var p in Ports)
                {
                    p.IsVisuallyMuted = false;
                }
                StatusMessage = "Showing all ports in terminal";
            }
            else
            {
                _mutedDeviceIds.Clear();
                port.IsVisuallyMuted = false;
                foreach (var other in others)
                {
                    other.IsVisuallyMuted = true;
                    _mutedDeviceIds.Add(other.StableId);
                }
                StatusMessage = $"Soloing {GetPortLabel(port)} in terminal (other ports remain connected in background)";
            }
        }
        else
        {
            port.IsVisuallyMuted = !port.IsVisuallyMuted;
            if (port.IsVisuallyMuted)
            {
                _mutedDeviceIds.Add(port.StableId);
                StatusMessage = $"Visually muted {GetPortLabel(port)} (still receiving in background)";
            }
            else
            {
                _mutedDeviceIds.Remove(port.StableId);
                StatusMessage = $"Unmuted {GetPortLabel(port)} in terminal";
            }
        }

        ApplyTerminalViewFilter();
    }

    public IReadOnlyList<TerminalLineSnapshot> GetVisibleSnapshots()
    {
        var snapshots = new List<TerminalLineSnapshot>();
        foreach (var item in FilteredTerminalLines)
        {
            if (item is TerminalLineViewModel line)
            {
                snapshots.Add(line.ToSnapshot());
            }
        }

        return snapshots;
    }

    public void SaveWindowLayout(double sidebarWidth, double windowWidth, double windowHeight)
    {
        _appSettings = (_appSettings with
        {
            SidebarWidth = sidebarWidth,
            WindowWidth = windowWidth,
            WindowHeight = windowHeight,
            TerminalFontSize = TerminalFontSize,
            TimestampMode = TimestampMode,
            ShowSystemMessages = ShowSystemMessages,
            AutoReleaseOnFlash = AutoReleaseOnFlash,
            McpEnabled = McpEnabled,
            McpPort = McpPort,
            LogDirectory = LogDirectory
        }).Sanitize();

        PersistAppSettings();
    }

    public IReadOnlyList<DeviceProfile> GetCompatibleOfflineProfilesFor(PortItemViewModel port)
    {
        if (!port.IsPresent)
        {
            return [];
        }

        var onlineIds = new HashSet<string>(
            _allDetectedDevices.Select(d => d.Identity.StableId),
            StringComparer.OrdinalIgnoreCase);

        return DeviceProfileMatcher.FindCompatibleOfflineProfiles(port.Identity, _profilesById, onlineIds);
    }

    public void AdoptOfflineProfile(PortItemViewModel targetPort, DeviceProfile sourceOfflineProfile)
    {
        if (!targetPort.IsPresent || targetPort.DeviceInfo is null)
        {
            return;
        }

        var adopted = DeviceProfileMatcher.AdoptProfile(sourceOfflineProfile, targetPort.DeviceInfo, targetPort.Identity);

        _profilesById.Remove(sourceOfflineProfile.StableId);
        _awaitingReconnectPreviousPort.Remove(sourceOfflineProfile.StableId);
        _profilesById[targetPort.StableId] = adopted;

        targetPort.ApplyAdoptedProfile(adopted);
        PersistProfiles();
        RebuildVisiblePorts();

        StatusMessage = $"Adopted profile '{adopted.DisplayName}' onto {targetPort.PortName}";
    }

    public void RetryPendingReconnects()
    {
        if (_mcpProtocolHandler.PruneIdleSessions() > 0)
        {
            RefreshMcpStateOnUi();
        }

        if (_leaseCoordinator.PruneExpired() > 0)
        {
            ApplyActiveLeasesOnUi();
        }

        if (IsAllPaused)
        {
            return;
        }

        var anyChanged = false;
        foreach (var port in Ports)
        {
            if (!port.IsPresent || !port.IsEnabled || !port.Settings.AutoReconnect || port.IsConnected || port.IsFlashingPaused)
            {
                continue;
            }

            if (_leaseCoordinator.IsPortLeased(port.PortName, out _))
            {
                continue;
            }

            if (!port.IsRetryingConnect && !_awaitingReconnectPreviousPort.ContainsKey(port.StableId))
            {
                continue;
            }

            if (TryConnectPort(port, isRetryAttempt: true))
            {
                anyChanged = true;
            }
        }

        if (anyChanged)
        {
            UpdateCounters();
        }
    }

    public void ApplyActiveLeasesOnUi()
    {
        var anyChanged = false;

        foreach (var port in Ports)
        {
            string? flashSource = null;
            var isLeased = port.IsPresent && _leaseCoordinator.IsPortLeased(port.PortName, out flashSource);

            if (isLeased)
            {
                if (!port.IsFlashingPaused)
                {
                    var wasOpen = port.IsConnected || _sessionManager.GetState(port.StableId) == SerialConnectionState.Connected;
                    _sessionManager.Disconnect(port.StableId);
                    _terminalEngine.CloseActiveLine(port.StableId);
                    port.SetFlashingPaused(true, flashSource);
                    anyChanged = true;

                    if (wasOpen && port.IsEnabled && !IsAllPaused)
                    {
                        _awaitingReconnectPreviousPort.TryAdd(port.StableId, port.PortName);
                        AppendSystemMessage($"Released {port.PortName} ({GetPortLabel(port)}) for {flashSource} — will auto-reconnect when finished");
                        StatusMessage = $"Released {port.PortName} for {flashSource}...";
                    }
                }
            }
            else if (port.IsFlashingPaused)
            {
                port.SetFlashingPaused(false);
                anyChanged = true;

                if (port.IsPresent && port.IsEnabled && !IsAllPaused)
                {
                    TryConnectPort(port, isRetryAttempt: false);
                }
            }
        }

        if (anyChanged)
        {
            UpdateCounters();
        }
    }

    public void FlushTerminalUpdates()
    {
        TickAutoBaudDetectorsOnUi();

        if (_mcpRedHoldUntil != DateTimeOffset.MinValue && DateTimeOffset.UtcNow >= _mcpRedHoldUntil)
        {
            _mcpRedHoldUntil = DateTimeOffset.MinValue;
            RefreshMcpStateOnUi();
        }

        var delta = _terminalEngine.DrainDelta();
        if (!delta.HasChanges)
        {
            return;
        }

        var hadLinesBefore = TerminalLines.Count > 0;
        var appendedAny = false;

        if (delta.WasCleared)
        {
            TerminalLines.Clear();
            _terminalLinesById.Clear();
            _lastLineTimestamp = null;
        }

        if (delta.TrimmedFromTopCount > 0)
        {
            var toRemove = Math.Min(delta.TrimmedFromTopCount, TerminalLines.Count);
            for (var i = 0; i < toRemove; i++)
            {
                var oldest = TerminalLines[0];
                _terminalLinesById.Remove(oldest.LineId);
                TerminalLines.RemoveAt(0);
            }

            if (TerminalLines.Count > 0)
            {
                TerminalLines[0].RefreshTimestamp(TimestampMode, previousTimestamp: null, updatePrevious: true);
            }
        }

        foreach (var updated in delta.UpdatedLines)
        {
            if (_terminalLinesById.TryGetValue(updated.LineId, out var vm))
            {
                vm.UpdateFrom(updated);
            }
        }

        foreach (var added in delta.AddedLines)
        {
            var vm = new TerminalLineViewModel(added, _lastLineTimestamp, TimestampMode);
            _lastLineTimestamp = added.StartTimestamp;
            TerminalLines.Add(vm);
            _terminalLinesById[added.LineId] = vm;
            appendedAny = true;
        }

        if (appendedAny || delta.WasCleared || delta.TrimmedFromTopCount > 0 || hadLinesBefore != (TerminalLines.Count > 0))
        {
            OnPropertyChanged(nameof(TerminalLineCount));
            OnPropertyChanged(nameof(HasTerminalLines));
            OnPropertyChanged(nameof(LineCountBadgeText));
        }

        if (appendedAny)
        {
            TerminalLinesAppended?.Invoke(this, EventArgs.Empty);
        }
    }

    public void HandleAutoBaudProgressOnUi(string deviceId, AutoBaudAction action, AutoBaudState state, int currentBaudRate)
    {
        var port = Ports.FirstOrDefault(p => p.StableId.Equals(deviceId, StringComparison.OrdinalIgnoreCase));
        if (port is null)
        {
            return;
        }

        if (action.LockedBaudRate is { } lockedBaud)
        {
            _autoBaudDetectors.TryRemove(deviceId, out _);
            port.CompleteAutoBaud(lockedBaud);
            _profilesById[port.StableId] = port.ToProfile();
            PersistProfiles();
            AppendSystemMessage($"Auto-detected {lockedBaud} bps on {GetPortLabel(port)} ({port.PortName})");
            StatusMessage = $"Auto-detected {lockedBaud} bps on {GetPortLabel(port)} ({port.PortName})";
            return;
        }

        if (action.IsExhausted)
        {
            _autoBaudDetectors.TryRemove(deviceId, out _);
            var fallback = action.SwitchToBaudRate ?? port.BaudRate;
            port.CompleteAutoBaud(fallback);
            _profilesById[port.StableId] = port.ToProfile();
            PersistProfiles();
            AppendSystemMessage($"Auto-baud could not detect text stream on {GetPortLabel(port)} ({port.PortName}) — reverted to {fallback} bps");
            StatusMessage = $"Auto-baud reverted to {fallback} bps on {port.PortName}";
            return;
        }

        port.SetAutoBaudProgress(state, currentBaudRate);

        if (action.EnteredVerifyingBaudRate is { } verifyingBaud)
        {
            StatusMessage = $"Verifying {verifyingBaud} bps on {GetPortLabel(port)} (3s sanity check)...";
        }
        else if (action.UnlockedFromVerifying && action.SwitchToBaudRate is { } nextBaud)
        {
            StatusMessage = $"Auto-baud unlocked on {GetPortLabel(port)} — probing {nextBaud} bps...";
        }
        else if (action.SwitchToBaudRate is { } switchedBaud)
        {
            StatusMessage = $"Auto-baud probing {switchedBaud} bps on {GetPortLabel(port)}...";
        }
    }

    private void TickAutoBaudDetectorsOnUi()
    {
        if (_autoBaudDetectors.IsEmpty)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var kvp in _autoBaudDetectors.ToArray())
        {
            var deviceId = kvp.Key;
            var detector = kvp.Value;
            var action = detector.OnTick(now);

            if (action.ForwardBytes is { Length: > 0 } replay)
            {
                var meta = _streamMetadataById.TryGetValue(deviceId, out var existing)
                    ? existing
                    : new PortStreamMetadata(deviceId, deviceId, PortColorPalette.DefaultColorHex);
                _terminalEngine.IngestBytes(replay, DateTimeOffset.Now, meta);
            }

            if (action.SwitchToBaudRate is { } nextBaud)
            {
                _sessionManager.TrySwitchBaudRate(deviceId, nextBaud);
            }

            if (action.LockedBaudRate.HasValue ||
                action.IsExhausted ||
                action.EnteredVerifyingBaudRate.HasValue ||
                action.SwitchToBaudRate.HasValue)
            {
                HandleAutoBaudProgressOnUi(deviceId, action, detector.State, detector.CurrentBaudRate);
            }
        }
    }

    public void HandlePortStateChangedOnUi(SerialPortStateChangedEventArgs args)
    {
        var port = Ports.FirstOrDefault(p => p.StableId.Equals(args.DeviceId, StringComparison.OrdinalIgnoreCase));
        if (port is not null)
        {
            if (args.State == SerialConnectionState.Error)
            {
                _terminalEngine.CloseActiveLine(port.StableId);

                if (!IsAllPaused && port.IsEnabled && port.Settings.AutoReconnect)
                {
                    var isFirstNotice = _awaitingReconnectPreviousPort.TryAdd(port.StableId, port.PortName);
                    port.SetRetrying(true, args.Message);

                    if (isFirstNotice)
                    {
                        AppendSystemMessage($"{GetPortLabel(port)} ({port.PortName}): {args.Message} — waiting to auto-reconnect...");
                    }

                    StatusMessage = $"Waiting to auto-reconnect {GetPortLabel(port)}...";
                }
                else
                {
                    port.SetConnectionState(SerialConnectionState.Error, args.Message);
                    AppendSystemMessage($"Error on {GetPortLabel(port)} ({port.PortName}): {args.Message}");

                    StatusMessage = args.Message ?? $"Error on {port.PortName}";
                }
            }
            else if (args.State == SerialConnectionState.Disconnected)
            {
                _terminalEngine.CloseActiveLine(port.StableId);
                if (!port.IsRetryingConnect)
                {
                    port.SetConnectionState(SerialConnectionState.Disconnected);
                }
            }
        }
        else if (args.State != SerialConnectionState.Connected)
        {
            _terminalEngine.CloseActiveLine(args.DeviceId);
        }

        UpdateCounters();
    }

    [RelayCommand]
    private void ToggleLogging()
    {
        if (IsLogging)
        {
            StopLoggingInternal();
        }
        else
        {
            StartLoggingInternal();
        }
    }

    [RelayCommand]
    private void ChooseLogFolder() => ChooseLogFolderRequested?.Invoke();

    [RelayCommand]
    private void ToggleAutoReleaseOnFlash()
    {
        AutoReleaseOnFlash = !AutoReleaseOnFlash;
        _appSettings = (_appSettings with { AutoReleaseOnFlash = AutoReleaseOnFlash }).Sanitize();
        PersistAppSettings();
        OnPropertyChanged(nameof(AutoFlashTooltip));
        UpdateWatcherActiveState();
        StatusMessage = AutoReleaseOnFlash
            ? "Auto-Flash enabled (releases COM port automatically during uploads)"
            : "Auto-Flash watcher disabled";
    }

    [RelayCommand]
    private void ToggleMcpServer()
    {
        if (!IsMcpListening)
        {
            _mcpHttpServer.StartOrRebind(McpPort);
        }

        McpEnabled = !McpEnabled;
        _mcpProtocolHandler.SetEnabled(McpEnabled);
        _appSettings = (_appSettings with { McpEnabled = McpEnabled }).Sanitize();
        PersistAppSettings();

        if (!McpEnabled)
        {
            _mcpRedHoldUntil = DateTimeOffset.MinValue;
        }

        RefreshMcpStateOnUi();

        if (!IsMcpListening && !string.IsNullOrWhiteSpace(McpBindError))
        {
            StatusMessage = $"MCP Server port conflict: {McpBindError}";
        }
        else
        {
            StatusMessage = McpEnabled
                ? $"MCP Server ON — AI access enabled at {McpSkillDocument.GetEndpointUrl(McpPort)}"
                : "MCP Server OFF — AI tool calls blocked until toggled ON";
        }
    }

    [RelayCommand]
    private void OpenMcpSettings() => OpenMcpSettingsRequested?.Invoke();

    public bool SetMcpPort(int newPort)
    {
        var clamped = newPort is >= AppSettings.MinMcpPort and <= AppSettings.MaxMcpPort
            ? newPort
            : AppSettings.DefaultMcpPort;

        McpPort = clamped;
        _appSettings = (_appSettings with { McpPort = clamped }).Sanitize();
        PersistAppSettings();

        var ok = _mcpHttpServer.StartOrRebind(clamped);
        RefreshMcpStateOnUi();

        if (ok)
        {
            StatusMessage = $"MCP Server listening on {McpSkillDocument.GetEndpointUrl(clamped)}";
        }
        else
        {
            StatusMessage = $"MCP Server warning: {McpBindError}";
            AppendSystemMessage($"MCP Server: {McpBindError}");
        }

        return ok;
    }

    public void RefreshMcpStateOnUi()
    {
        var snapshot = _mcpHttpServer.GetSnapshot();
        IsMcpListening = snapshot.IsListening;
        McpBindError = snapshot.BindError;

        var totalCalls = snapshot.ConnectedSessions.Sum(s => s.ToolCallCount);
        if (snapshot.IsEnabled && (snapshot.IsBusy || totalCalls > _lastObservedMcpToolCalls))
        {
            _mcpRedHoldUntil = DateTimeOffset.UtcNow.AddMilliseconds(1300);
        }
        _lastObservedMcpToolCalls = totalCalls;

        IsMcpInUse = snapshot.IsEnabled && (snapshot.IsBusy || DateTimeOffset.UtcNow < _mcpRedHoldUntil);

        var sessions = snapshot.ConnectedSessions;
        HasConnectedAiClients = sessions.Count > 0;

        if (sessions.Count == 0)
        {
            AiStatusBarText = string.Empty;
            AiStatusBarTooltip = string.Empty;
        }
        else if (sessions.Count == 1)
        {
            var s = sessions[0];
            var display = FormatAiClientName(s.ClientName, s.ClientVersion);
            if (!string.IsNullOrWhiteSpace(s.ActiveWaitPattern))
            {
                AiStatusBarText = $"{display} • waiting for \"{TruncateInline(s.ActiveWaitPattern, 24)}\"";
            }
            else if (!snapshot.IsEnabled)
            {
                AiStatusBarText = $"{display} (locked)";
            }
            else
            {
                AiStatusBarText = display;
            }
        }
        else
        {
            var names = string.Join(", ", sessions.Select(s => s.ClientName).Distinct(StringComparer.OrdinalIgnoreCase).Take(2));
            if (snapshot.ActiveWaitPatterns.Count > 0)
            {
                AiStatusBarText = $"{sessions.Count} AI clients • waiting for \"{TruncateInline(snapshot.ActiveWaitPatterns[0], 20)}\"";
            }
            else
            {
                AiStatusBarText = $"{sessions.Count} AI clients ({names})";
            }
        }

        if (sessions.Count > 0)
        {
            var lines = new List<string>
            {
                $"SerialWorkBench MCP ({(snapshot.IsEnabled ? "ON" : "OFF / Locked")})",
                $"Endpoint: {McpSkillDocument.GetEndpointUrl(snapshot.Port)}",
                string.Empty
            };

            foreach (var s in sessions)
            {
                var display = FormatAiClientName(s.ClientName, s.ClientVersion);
                var waitNote = string.IsNullOrWhiteSpace(s.ActiveWaitPattern)
                    ? string.Empty
                    : $" • waiting for \"{s.ActiveWaitPattern}\"";
                lines.Add($"• {display} — {s.ToolCallCount} call(s), connected {s.ConnectedAt.ToLocalTime():HH:mm:ss}{waitNote}");
            }

            AiStatusBarTooltip = string.Join(Environment.NewLine, lines);
        }

        OnPropertyChanged(nameof(McpVisualState));
        OnPropertyChanged(nameof(McpButtonTooltip));
    }

    [RelayCommand]
    private void ToggleSystemMessages()
    {
        ShowSystemMessages = !ShowSystemMessages;
        _appSettings = (_appSettings with { ShowSystemMessages = ShowSystemMessages }).Sanitize();
        PersistAppSettings();
        OnPropertyChanged(nameof(SystemBadgeText));
        ApplyTerminalViewFilter();
        StatusMessage = ShowSystemMessages ? "Showing [System] messages" : "Hiding [System] messages";
    }

    [RelayCommand]
    private void CycleTimestampMode()
    {
        TimestampMode = TimestampMode switch
        {
            TimestampDisplayMode.WallClock => TimestampDisplayMode.DeltaMs,
            TimestampDisplayMode.DeltaMs => TimestampDisplayMode.WallClockAndDelta,
            _ => TimestampDisplayMode.WallClock
        };

        foreach (var line in TerminalLines)
        {
            line.RefreshTimestamp(TimestampMode);
        }

        _appSettings = (_appSettings with { TimestampMode = TimestampMode }).Sanitize();
        PersistAppSettings();
        OnPropertyChanged(nameof(TimestampModeButtonText));
        OnPropertyChanged(nameof(TimestampBadgeText));
        StatusMessage = $"Timestamp mode: {TimestampModeButtonText}";
    }

    [RelayCommand]
    private void ZoomIn() => SetTerminalFontSize(TerminalFontSize + 1.0);

    [RelayCommand]
    private void ZoomOut() => SetTerminalFontSize(TerminalFontSize - 1.0);

    [RelayCommand]
    private void ResetZoom() => SetTerminalFontSize(AppSettings.DefaultFontSize);

    public void SetTerminalFontSize(double size)
    {
        var clamped = Math.Clamp(Math.Round(size), AppSettings.MinFontSize, AppSettings.MaxFontSize);
        if (Math.Abs(TerminalFontSize - clamped) < 0.01)
        {
            return;
        }

        TerminalFontSize = clamped;
        _appSettings = (_appSettings with { TerminalFontSize = clamped }).Sanitize();
        PersistAppSettings();
        OnPropertyChanged(nameof(FontSizeLabel));
    }

    [RelayCommand]
    private void ClearFilter() => FilterText = string.Empty;

    [RelayCommand]
    private void TogglePauseAll()
    {
        IsAllPaused = !IsAllPaused;
        OnPropertyChanged(nameof(PauseAllButtonText));
        OnPropertyChanged(nameof(PauseAllTooltip));

        if (IsAllPaused)
        {
            _sessionManager.DisconnectAll();
            foreach (var port in Ports)
            {
                _terminalEngine.CloseActiveLine(port.StableId);
                port.SetPaused(true);
            }

            AppendSystemMessage("All COM ports paused (released for firmware flashing)");
            StatusMessage = "All ports paused — safe to flash firmware";
        }
        else
        {
            AppendSystemMessage("Resuming active COM ports...");

            foreach (var port in Ports)
            {
                port.SetPaused(false);
                if (port.IsPresent && port.IsEnabled)
                {
                    TryConnectPort(port, isRetryAttempt: false);
                }
            }

            StatusMessage = $"Resumed • {ConnectedPortCount} port(s) connected";
        }

        UpdateCounters();
    }

    [RelayCommand]
    private void OpenFilterSettings()
        => OpenFilterSettingsRequested?.Invoke();

    [RelayCommand]
    private void ClearTerminal()
    {
        _terminalEngine.Clear();
        FlushTerminalUpdates();
        StatusMessage = "Terminal cleared";
    }

    [RelayCommand]
    private void ToggleAutoScroll()
    {
        AutoScrollEnabled = !AutoScrollEnabled;
        if (AutoScrollEnabled)
        {
            TerminalLinesAppended?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnFilterTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasFilterText));
        OnPropertyChanged(nameof(ActiveFilterQuery));
        ApplyTerminalViewFilter();
    }

    private void StartLoggingInternal()
    {
        try
        {
            var existing = _terminalEngine.GetAllLinesSnapshot();
            var path = _sessionLogger.Start(LogDirectory, existing);
            IsLogging = true;
            OnPropertyChanged(nameof(LogButtonText));
            OnPropertyChanged(nameof(LogTooltip));
            StatusMessage = $"Logging live to {System.IO.Path.GetFileName(path)} ({LogDirectory})";
        }
        catch (Exception ex)
        {
            IsLogging = false;
            OnPropertyChanged(nameof(LogButtonText));
            OnPropertyChanged(nameof(LogTooltip));
            StatusMessage = $"Could not start logging: {ex.Message}";
        }
    }

    private void StopLoggingInternal()
    {
        var openLines = _terminalEngine.GetAllLinesSnapshot();
        var written = _sessionLogger.LinesWritten;
        var lastPath = _sessionLogger.CurrentFilePath;
        _sessionLogger.Stop(openLines);
        IsLogging = false;
        OnPropertyChanged(nameof(LogButtonText));
        OnPropertyChanged(nameof(LogTooltip));
        StatusMessage = lastPath is not null
            ? $"Stopped logging ({written:N0} lines saved to {System.IO.Path.GetFileName(lastPath)})"
            : "Stopped logging";
    }

    private void OnEngineLineCompleted(TerminalLineSnapshot snapshot)
    {
        if (_sessionLogger.IsLogging)
        {
            _sessionLogger.WriteLine(snapshot);
        }
    }

    private void ApplyTerminalViewFilter()
    {
        BeforeTerminalViewFilterApplied?.Invoke(this, EventArgs.Empty);

        if (!IsTerminalFiltered)
        {
            FilteredTerminalLines.Filter = null;
        }
        else
        {
            var query = FilterText?.Trim() ?? string.Empty;
            var hasQuery = query.Length > 0;
            var showSystem = ShowSystemMessages;

            FilteredTerminalLines.Filter = obj =>
            {
                if (obj is not TerminalLineViewModel line)
                {
                    return false;
                }

                if (line.IsSystemNote && !showSystem)
                {
                    return false;
                }

                if (_mutedDeviceIds.Contains(line.DeviceId))
                {
                    return false;
                }

                if (!hasQuery)
                {
                    return true;
                }

                return line.Text.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       line.PortLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       line.TimestampText.Contains(query, StringComparison.OrdinalIgnoreCase);
            };
        }

        OnPropertyChanged(nameof(IsTerminalFiltered));
        OnPropertyChanged(nameof(LineCountBadgeText));

        AfterTerminalViewFilterApplied?.Invoke(this, EventArgs.Empty);

        if (AutoScrollEnabled)
        {
            TerminalLinesAppended?.Invoke(this, EventArgs.Empty);
        }
    }

    private int CountVisibleLines()
    {
        var count = 0;
        foreach (var _ in FilteredTerminalLines)
        {
            count++;
        }

        return count;
    }

    private void RebuildVisiblePorts()
    {
        var existingById = Ports.ToDictionary(p => p.StableId, StringComparer.OrdinalIgnoreCase);
        var onlineList = new List<PortItemViewModel>(_allDetectedDevices.Count);
        var allDetectedIds = new HashSet<string>(
            _allDetectedDevices.Select(d => d.Identity.StableId),
            StringComparer.OrdinalIgnoreCase);
        var anyProfileChanged = false;

        foreach (var entry in _allDetectedDevices)
        {
            var device = entry.DeviceInfo;
            var identity = entry.Identity;
            var decision = DeviceFilterEvaluator.Evaluate(device, identity, FilterConfiguration);

            if (!decision.IsVisible)
            {
                if (_sessionManager.GetState(identity.StableId) == SerialConnectionState.Connected)
                {
                    _sessionManager.Disconnect(identity.StableId);
                    _terminalEngine.CloseActiveLine(identity.StableId);
                    var label = existingById.TryGetValue(identity.StableId, out var hiddenVm)
                        ? GetPortLabel(hiddenVm)
                        : device.PortName;
                    AppendSystemMessage($"Disconnected {label} ({device.PortName}) — hidden by Device Filter");
                }
                else
                {
                    _sessionManager.Disconnect(identity.StableId);
                    _terminalEngine.CloseActiveLine(identity.StableId);
                }

                _awaitingReconnectPreviousPort.Remove(identity.StableId);
                continue;
            }

            if (existingById.TryGetValue(identity.StableId, out var existingVm))
            {
                var wasOffline = !existingVm.IsPresent;
                var previousComPort = existingVm.PortName;
                existingVm.UpdateHardwareSnapshot(device, identity);
                existingVm.SetPaused(IsAllPaused);

                _profilesById[identity.StableId] = existingVm.ToProfile();
                UpdateStreamMetadata(existingVm);

                if (wasOffline && existingVm.IsEnabled && existingVm.Settings.AutoReconnect && !IsAllPaused)
                {
                    _awaitingReconnectPreviousPort.TryAdd(existingVm.StableId, previousComPort);
                    TryConnectPort(existingVm, isRetryAttempt: false);
                }
                else if (existingVm.IsEnabled && !IsAllPaused && !existingVm.IsConnected)
                {
                    TryConnectPort(existingVm, isRetryAttempt: existingVm.IsRetryingConnect);
                }

                onlineList.Add(existingVm);
                continue;
            }

            var profile = DeviceProfileMatcher.FindExactMatch(identity, _profilesById);
            if (profile is null)
            {
                var usedColors = _profilesById.Values.Select(p => p.ColorHex)
                    .Concat(onlineList.Select(p => p.ColorHex));

                profile = new DeviceProfile
                {
                    StableId = identity.StableId,
                    DisplayName = SuggestDefaultName(device, identity),
                    ColorHex = PortColorPalette.PickNextColor(usedColors),
                    Settings = new SerialPortSettings { BaudRate = 115200, AutoBaudPending = true },
                    IsEnabled = false,
                    IdentityTier = identity.Tier,
                    ChipFamily = identity.ChipFamily,
                    Vid = identity.Vid,
                    Pid = identity.Pid,
                    LastKnownPortName = device.PortName,
                    LastSeenUtc = DateTimeOffset.UtcNow
                };

                _profilesById[identity.StableId] = profile;
                anyProfileChanged = true;
            }
            else
            {
                var portChanged = !string.Equals(profile.LastKnownPortName, device.PortName, StringComparison.OrdinalIgnoreCase);
                profile = profile with
                {
                    LastKnownPortName = device.PortName,
                    ChipFamily = identity.ChipFamily,
                    IdentityTier = identity.Tier,
                    Vid = identity.Vid ?? profile.Vid,
                    Pid = identity.Pid ?? profile.Pid,
                    LastSeenUtc = DateTimeOffset.UtcNow
                };
                _profilesById[identity.StableId] = profile;
                if (portChanged)
                {
                    anyProfileChanged = true;
                }
            }

            var vm = new PortItemViewModel(device, identity, profile, OnPortModified, OnOpenPortSettings, OnForgetPort);
            vm.IsVisuallyMuted = _mutedDeviceIds.Contains(vm.StableId);
            vm.SetPaused(IsAllPaused);
            UpdateStreamMetadata(vm);
            if (vm.IsEnabled && !IsAllPaused)
            {
                TryConnectPort(vm, isRetryAttempt: false);
            }

            onlineList.Add(vm);
        }

        var offlineList = new List<PortItemViewModel>();
        foreach (var profile in _profilesById.Values.OrderByDescending(p => p.IsEnabled).ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            if (allDetectedIds.Contains(profile.StableId))
            {
                continue;
            }

            if (IsOfflineProfileHidden(profile, FilterConfiguration))
            {
                continue;
            }

            if (existingById.TryGetValue(profile.StableId, out var existingVm))
            {
                var wasOnline = existingVm.IsPresent;
                var lastPort = existingVm.PortName;

                if (wasOnline)
                {
                    _sessionManager.Disconnect(existingVm.StableId);
                    _terminalEngine.CloseActiveLine(existingVm.StableId);
                    existingVm.MarkOffline();

                    if (!IsAllPaused && existingVm.IsEnabled && existingVm.Settings.AutoReconnect)
                    {
                        if (_awaitingReconnectPreviousPort.TryAdd(existingVm.StableId, lastPort))
                        {
                            AppendSystemMessage($"{GetPortLabel(existingVm)} ({lastPort}) unplugged — waiting to auto-reconnect...");
                        }
                    }
                    else if (wasOnline && existingVm.IsEnabled)
                    {
                        AppendSystemMessage($"Disconnected {GetPortLabel(existingVm)} ({lastPort}) — unplugged");
                    }
                }

                existingVm.SetPaused(IsAllPaused);
                offlineList.Add(existingVm);
            }
            else
            {
                var offlineVm = PortItemViewModel.CreateOffline(profile, OnPortModified, OnOpenPortSettings, OnForgetPort);
                offlineVm.IsVisuallyMuted = _mutedDeviceIds.Contains(offlineVm.StableId);
                offlineVm.SetPaused(IsAllPaused);
                if (!IsAllPaused && offlineVm.IsEnabled && offlineVm.Settings.AutoReconnect)
                {
                    _awaitingReconnectPreviousPort.TryAdd(offlineVm.StableId, offlineVm.PortName);
                }

                offlineList.Add(offlineVm);
            }
        }

        Ports.Clear();
        foreach (var item in onlineList)
        {
            Ports.Add(item);
        }

        foreach (var item in offlineList)
        {
            Ports.Add(item);
        }

        if (anyProfileChanged)
        {
            PersistProfiles();
        }

        UpdateCounters();
        StatusMessage = BuildStatusSummary();
    }

    private void OnPortModified(PortItemViewModel port)
    {
        _profilesById[port.StableId] = port.ToProfile();
        UpdateStreamMetadata(port);

        var label = GetPortLabel(port);
        foreach (var line in TerminalLines)
        {
            if (line.DeviceId.Equals(port.StableId, StringComparison.OrdinalIgnoreCase))
            {
                line.UpdatePortAppearance(label, port.ColorHex);
            }
        }

        if (!port.IsEnabled)
        {
            _awaitingReconnectPreviousPort.Remove(port.StableId);
            port.SetRetrying(false);
        }

        if (port.IsPresent && !IsAllPaused)
        {
            SyncSessionStateForPort(port);
        }
        else if (!port.IsPresent)
        {
            if (!IsAllPaused && port.IsEnabled && port.Settings.AutoReconnect)
            {
                _awaitingReconnectPreviousPort.TryAdd(port.StableId, port.PortName);
            }
        }

        PersistProfiles();
        UpdateCounters();
    }

    private void OnForgetPort(PortItemViewModel port)
    {
        if (port.IsPresent)
        {
            return;
        }

        _sessionManager.Disconnect(port.StableId);
        _awaitingReconnectPreviousPort.Remove(port.StableId);
        _mutedDeviceIds.Remove(port.StableId);
        _profilesById.Remove(port.StableId);
        Ports.Remove(port);
        PersistProfiles();
        ApplyTerminalViewFilter();
        UpdateCounters();
        StatusMessage = $"Forgot offline device '{port.DisplayName}'";
    }

    private void SyncSessionStateForPort(PortItemViewModel port)
    {
        if (port.IsEnabled)
        {
            TryConnectPort(port, isRetryAttempt: false);
        }
        else
        {
            var wasConnected = port.IsConnected || _sessionManager.GetState(port.StableId) == SerialConnectionState.Connected;
            _autoBaudDetectors.TryRemove(port.StableId, out _);
            _sessionManager.Disconnect(port.StableId);
            _terminalEngine.CloseActiveLine(port.StableId);
            _awaitingReconnectPreviousPort.Remove(port.StableId);
            port.SetRetrying(false);
            port.SetConnectionState(SerialConnectionState.Disconnected);

            if (wasConnected)
            {
                AppendSystemMessage($"Disconnected {GetPortLabel(port)} ({port.PortName})");
            }

            StatusMessage = $"Disconnected {GetPortLabel(port)} ({port.PortName})";
        }
    }

    private bool TryConnectPort(PortItemViewModel port, bool isRetryAttempt)
    {
        if (!port.IsPresent || IsAllPaused)
        {
            return false;
        }

        if (_leaseCoordinator.IsPortLeased(port.PortName, out var flashSource))
        {
            port.SetFlashingPaused(true, flashSource);
            return false;
        }

        var wasConnected = port.IsConnected && _sessionManager.GetState(port.StableId) == SerialConnectionState.Connected;
        var initialBaud = port.BaudRate;

        if (port.IsAutoBaudPending)
        {
            var detector = new AutoBaudDetector(fallbackBaudRate: port.BaudRate);
            _autoBaudDetectors[port.StableId] = detector;
            initialBaud = detector.CurrentBaudRate;
            port.SetAutoBaudProgress(AutoBaudState.Probing, initialBaud);
        }
        else
        {
            _autoBaudDetectors.TryRemove(port.StableId, out _);
        }

        var settings = port.Settings with { BaudRate = initialBaud };
        var ok = _sessionManager.Connect(port.StableId, port.PortName, settings, out var err);

        if (ok)
        {
            port.SetConnectionState(SerialConnectionState.Connected);

            var baudNote = port.IsAutoBaudPending
                ? $"Auto-baud probing from {initialBaud}"
                : $"{port.BaudRate} {port.FramingSummary}";

            if (_awaitingReconnectPreviousPort.Remove(port.StableId, out var prevPort))
            {
                var movedNote = !string.IsNullOrWhiteSpace(prevPort) &&
                                !prevPort.Equals(port.PortName, StringComparison.OrdinalIgnoreCase)
                    ? $" (was {prevPort})"
                    : string.Empty;

                AppendSystemMessage($"Reconnected {GetPortLabel(port)} on {port.PortName}{movedNote} @ {baudNote}");
                StatusMessage = $"Reconnected {GetPortLabel(port)} on {port.PortName}{movedNote}";
            }
            else if (!wasConnected)
            {
                AppendSystemMessage($"Connected {GetPortLabel(port)} ({port.PortName} @ {baudNote})");
                StatusMessage = $"Connected to {GetPortLabel(port)} ({port.PortName} @ {baudNote})";
            }
            else if (port.IsAutoBaudPending)
            {
                AppendSystemMessage($"Started Auto-baud on {GetPortLabel(port)} ({port.PortName}, probing from {initialBaud} bps)");
                StatusMessage = $"Auto-baud probing {initialBaud} bps on {GetPortLabel(port)}...";
            }
            else
            {
                StatusMessage = $"Updated {GetPortLabel(port)} ({port.PortName} @ {baudNote})";
            }

            return true;
        }

        _autoBaudDetectors.TryRemove(port.StableId, out _);

        if (port.Settings.AutoReconnect)
        {
            var isFirstNotice = _awaitingReconnectPreviousPort.TryAdd(port.StableId, port.PortName);
            port.SetRetrying(true, err);

            if (!isRetryAttempt && isFirstNotice && !string.IsNullOrWhiteSpace(err))
            {
                AppendSystemMessage($"{GetPortLabel(port)} ({port.PortName}): {err} — retrying automatically...");
                StatusMessage = $"{err} (retrying...)";
            }
        }
        else
        {
            port.SetConnectionState(SerialConnectionState.Error, err);
            AppendSystemMessage($"Error opening {GetPortLabel(port)} ({port.PortName}): {err}");
            StatusMessage = err ?? $"Failed to open {port.PortName}";
        }

        return false;
    }

    private void AppendSystemMessage(string message)
    {
        _terminalEngine.AppendSystemNote(
            "system",
            "System",
            PortColorPalette.SystemMessageColorHex,
            message,
            DateTimeOffset.Now);
    }

    private bool IsOfflineProfileHidden(DeviceProfile profile, DeviceFilterConfiguration config)
    {
        var syntheticDevice = new SerialDeviceInfo
        {
            PortName = profile.LastKnownPortName ?? "COM0",
            FriendlyName = profile.DisplayName,
            Description = profile.ChipFamily,
            BusReportedDescription = profile.ChipFamily
        };

        var syntheticIdentity = new DeviceIdentity
        {
            StableId = profile.StableId,
            Tier = profile.IdentityTier,
            Vid = profile.Vid,
            Pid = profile.Pid,
            ChipFamily = profile.ChipFamily,
            Summary = string.Empty
        };

        return !DeviceFilterEvaluator.Evaluate(syntheticDevice, syntheticIdentity, config).IsVisible;
    }

    private string BuildStatusSummary()
    {
        if (IsAllPaused)
        {
            return "All ports paused — safe to flash firmware";
        }

        var parts = new List<string>
        {
            HiddenPortCount > 0
                ? $"Showing {DetectedPortCount} online ({HiddenPortCount} hidden)"
                : $"{DetectedPortCount} online"
        };

        if (OfflinePortCount > 0)
        {
            parts.Add($"{OfflinePortCount} offline");
        }

        parts.Add($"{ConnectedPortCount} connected");

        if (WaitingPortCount > 0)
        {
            parts.Add($"{WaitingPortCount} waiting");
        }

        return string.Join(" • ", parts);
    }

    private void OnSerialDataReceived(object? sender, SerialDataReceivedEventArgs e)
    {
        var meta = _streamMetadataById.TryGetValue(e.DeviceId, out var existing)
            ? existing
            : new PortStreamMetadata(e.DeviceId, e.PortName, PortColorPalette.DefaultColorHex);

        if (_autoBaudDetectors.TryGetValue(e.DeviceId, out var detector))
        {
            var action = detector.OnBytesReceived(e.Data.AsSpan(0, e.Length), DateTimeOffset.UtcNow);
            ProcessBackgroundAutoBaudAction(e.DeviceId, detector, action, e.Timestamp, meta);
            return;
        }

        _terminalEngine.IngestBytes(e.Data.AsSpan(0, e.Length), e.Timestamp, meta);
    }

    private void OnSerialFramingError(object? sender, SerialFramingErrorEventArgs e)
    {
        if (!_autoBaudDetectors.TryGetValue(e.DeviceId, out var detector))
        {
            return;
        }

        var action = detector.OnFramingError(DateTimeOffset.UtcNow);
        if (action.SwitchToBaudRate is { } nextBaud)
        {
            _sessionManager.TrySwitchBaudRate(e.DeviceId, nextBaud);
        }

        if (action.SwitchToBaudRate.HasValue || action.IsExhausted || action.UnlockedFromVerifying)
        {
            AutoBaudProgressReceived?.Invoke(e.DeviceId, action, detector.State, detector.CurrentBaudRate);
        }
    }

    private void ProcessBackgroundAutoBaudAction(
        string deviceId,
        AutoBaudDetector detector,
        AutoBaudAction action,
        DateTimeOffset timestamp,
        PortStreamMetadata meta)
    {
        if (action.ForwardBytes is { Length: > 0 } bytesToEmit)
        {
            _terminalEngine.IngestBytes(bytesToEmit, timestamp, meta);
        }

        if (action.SwitchToBaudRate is { } nextBaud)
        {
            _sessionManager.TrySwitchBaudRate(deviceId, nextBaud);
        }

        if (action.LockedBaudRate.HasValue ||
            action.IsExhausted ||
            action.EnteredVerifyingBaudRate.HasValue ||
            action.UnlockedFromVerifying ||
            action.SwitchToBaudRate.HasValue)
        {
            AutoBaudProgressReceived?.Invoke(deviceId, action, detector.State, detector.CurrentBaudRate);
        }
    }

    private void OnSerialStateChanged(object? sender, SerialPortStateChangedEventArgs e)
        => PortStateChangedReceived?.Invoke(e);

    private void UpdateStreamMetadata(PortItemViewModel port)
    {
        _streamMetadataById[port.StableId] = new PortStreamMetadata(
            port.StableId,
            GetPortLabel(port),
            port.ColorHex,
            port.Settings.LineEndingMode);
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

    private void PersistAppSettings()
    {
        try
        {
            _appSettingsStore.Save(_appSettings);
        }
        catch
        {
            // Non-fatal UI preference save failure
        }
    }

    private void OnLeasesChanged(object? sender, EventArgs e)
        => LeasesChangedReceived?.Invoke();

    private void OnMcpStatusChanged(object? sender, EventArgs e)
        => McpStatusChangedReceived?.Invoke();

    private Task<T> RunOnUiAsync<T>(Func<T> func, CancellationToken ct)
    {
        if (_uiInvoker is null)
        {
            return Task.FromResult(func());
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = _uiInvoker(() =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
                return;
            }

            try
            {
                tcs.TrySetResult(func());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    private McpWorkbenchState CaptureMcpWorkbenchStateOnUi()
    {
        var visible = Ports.Select(ToMcpDeviceInfo).ToList();
        var visibleIds = new HashSet<string>(visible.Select(d => d.DeviceId), StringComparer.OrdinalIgnoreCase);

        var hidden = new List<McpDeviceInfo>();
        foreach (var entry in _allDetectedDevices)
        {
            if (visibleIds.Contains(entry.Identity.StableId))
            {
                continue;
            }

            hidden.Add(new McpDeviceInfo(
                entry.Identity.StableId,
                entry.DeviceInfo.FriendlyName,
                entry.DeviceInfo.PortName,
                entry.Identity.ChipFamily,
                0,
                string.Empty,
                "HIDDEN",
                "N/A",
                IsPresent: true,
                IsEnabled: false,
                IsConnected: false,
                IsUiMuted: false,
                IsHiddenByDeviceFilter: true,
                ColorHex: PortColorPalette.SystemMessageColorHex));
        }

        return new McpWorkbenchState(
            visible,
            hidden,
            IsAllPaused,
            ActiveFilterQuery,
            ShowSystemMessages,
            _terminalEngine.MaxScrollbackLines);
    }

    private McpConnectionResult SetMcpDeviceConnectionOnUi(string deviceQuery, bool connect, int? baudRate, bool useAutoBaud)
    {
        var trimmed = deviceQuery.Trim();

        // Find exact match first, then partial match among visible (Device-Filter-approved) devices
        var matchedPort = Ports.FirstOrDefault(p =>
            p.StableId.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
            p.PortName.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
            GetPortLabel(p).Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            ?? Ports.FirstOrDefault(p => GetPortLabel(p).Contains(trimmed, StringComparison.OrdinalIgnoreCase));

        if (matchedPort is null)
        {
            var hiddenMatch = _allDetectedDevices.FirstOrDefault(d =>
                d.Identity.StableId.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
                d.DeviceInfo.PortName.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
                d.DeviceInfo.FriendlyName.Contains(trimmed, StringComparison.OrdinalIgnoreCase));

            if (hiddenMatch is not null)
            {
                return new McpConnectionResult(
                    false,
                    $"Device '{hiddenMatch.DeviceInfo.PortName}' ({hiddenMatch.DeviceInfo.FriendlyName}) is excluded by the user's Device Filter and cannot be controlled via MCP.",
                    null);
            }

            return new McpConnectionResult(false, $"No visible serial device matched '{deviceQuery}'. Call list_devices to see available devices.", null);
        }

        if (connect)
        {
            if (!matchedPort.IsPresent)
            {
                return new McpConnectionResult(false, $"Device '{GetPortLabel(matchedPort)}' is currently offline (unplugged).", ToMcpDeviceInfo(matchedPort));
            }

            if (IsAllPaused)
            {
                return new McpConnectionResult(false, "Cannot connect while SerialWorkBench is in 'Pause All' mode.", ToMcpDeviceInfo(matchedPort));
            }

            if (matchedPort.IsFlashingPaused)
            {
                return new McpConnectionResult(false, $"Cannot connect '{GetPortLabel(matchedPort)}' while firmware flashing is in progress.", ToMcpDeviceInfo(matchedPort));
            }

            if (useAutoBaud)
            {
                matchedPort.SelectedBaudOption = PortItemViewModel.AutoBaudOption;
            }
            else if (baudRate.HasValue)
            {
                if (baudRate.Value < 300 || baudRate.Value > 4_000_000)
                {
                    return new McpConnectionResult(false, $"Baud rate {baudRate.Value} is out of valid range (300 - 4000000).", ToMcpDeviceInfo(matchedPort));
                }

                matchedPort.ApplySettings(matchedPort.Settings with { BaudRate = baudRate.Value, AutoBaudPending = false });
            }

            if (!matchedPort.IsEnabled)
            {
                matchedPort.IsEnabled = true;
            }
            else if (!matchedPort.IsConnected)
            {
                TryConnectPort(matchedPort, isRetryAttempt: false);
            }

            var updated = ToMcpDeviceInfo(matchedPort);
            return new McpConnectionResult(
                matchedPort.IsConnected || matchedPort.IsEnabled,
                matchedPort.IsConnected
                    ? $"Connected {updated.Name} ({updated.PortName} @ {(matchedPort.IsAutoBaudPending ? "Auto" : updated.BaudRate.ToString())} bps)."
                    : $"Enabled {updated.Name} ({updated.PortName}) — state: {updated.State}.",
                updated);
        }
        else
        {
            if (matchedPort.IsEnabled)
            {
                matchedPort.IsEnabled = false;
            }

            var updated = ToMcpDeviceInfo(matchedPort);
            return new McpConnectionResult(true, $"Disconnected {updated.Name} ({updated.PortName}).", updated);
        }
    }

    private void NotifyMcpAccessDeniedOnUi(string clientName, string toolName)
    {
        var label = string.IsNullOrWhiteSpace(clientName) ? "An AI agent" : clientName;
        StatusMessage = $"{label} requested MCP access ({toolName}) — toggle MCP Server ON to allow";
        RefreshMcpStateOnUi();
    }

    private static McpDeviceInfo ToMcpDeviceInfo(PortItemViewModel port)
    {
        var state = port.IsPausedBadgeVisible
            ? "PAUSED"
            : port.IsFlashingBadgeVisible
                ? "FLASHING"
                : port.IsLiveBadgeVisible
                    ? "LIVE"
                    : port.IsAutoBaudBadgeVisible
                        ? port.AutoBaudBadgeText
                        : port.IsWaitingBadgeVisible
                            ? "WAITING"
                            : !port.IsPresent
                                ? "OFFLINE"
                                : "DISCONNECTED";

        var autoBaudState = port.IsAutoBaudPending
            ? port.AutoBaudState.ToString()
            : "Locked";

        return new McpDeviceInfo(
            port.StableId,
            GetPortLabel(port),
            port.PortName,
            port.ChipFamily,
            port.BaudRate,
            port.FramingSummary,
            state,
            autoBaudState,
            port.IsPresent,
            port.IsEnabled,
            port.IsConnected,
            port.IsVisuallyMuted,
            IsHiddenByDeviceFilter: false,
            port.ColorHex);
    }

    private static string FormatAiClientName(string clientName, string clientVersion)
    {
        var name = string.IsNullOrWhiteSpace(clientName) ? "AI Client" : clientName.Trim();
        if (string.IsNullOrWhiteSpace(clientVersion))
        {
            return name;
        }

        var normalizedVer = clientVersion.Trim().TrimStart('v', 'V');
        return string.IsNullOrWhiteSpace(normalizedVer) ? name : $"{name} v{normalizedVer}";
    }

    private static string TruncateInline(string text, int maxLen)
        => text.Length <= maxLen ? text : text.Substring(0, maxLen - 1) + "…";

    private sealed class MainViewModelMcpBridge(MainViewModel owner, string appVersion) : IMcpWorkbenchBridge
    {
        public InterleavedTerminalEngine TerminalEngine => owner._terminalEngine;
        public string AppVersion => appVersion;

        public Task<McpWorkbenchState> GetWorkbenchStateAsync(CancellationToken ct)
            => owner.RunOnUiAsync(owner.CaptureMcpWorkbenchStateOnUi, ct);

        public Task<McpConnectionResult> SetDeviceConnectionAsync(
            string deviceQuery,
            bool connect,
            int? baudRate,
            bool useAutoBaud,
            CancellationToken ct)
            => owner.RunOnUiAsync(() => owner.SetMcpDeviceConnectionOnUi(deviceQuery, connect, baudRate, useAutoBaud), ct);

        public void NotifyAccessDenied(string clientName, string toolName)
        {
            if (owner._uiInvoker is not null)
            {
                _ = owner._uiInvoker(() => owner.NotifyMcpAccessDeniedOnUi(clientName, toolName));
            }
            else
            {
                owner.NotifyMcpAccessDeniedOnUi(clientName, toolName);
            }
        }
    }

    private Task SyncLeasesOnUiAsync()
    {
        if (_uiInvoker is not null)
        {
            return _uiInvoker(ApplyActiveLeasesOnUi);
        }

        ApplyActiveLeasesOnUi();
        return Task.CompletedTask;
    }

    private void UpdateWatcherActiveState()
    {
        // Only tick the process watcher while Auto-Flash is ON, not manually paused, and at least one port is LIVE!
        var shouldWatch = !_disposed &&
                          AutoReleaseOnFlash &&
                          !IsAllPaused &&
                          Ports.Any(p => p.IsConnected);

        _flasherWatcher.SetActive(shouldWatch);
    }

    private void UpdateCounters()
    {
        OnPropertyChanged(nameof(DetectedPortCount));
        OnPropertyChanged(nameof(OfflinePortCount));
        OnPropertyChanged(nameof(TotalDetectedPortCount));
        OnPropertyChanged(nameof(HiddenPortCount));
        OnPropertyChanged(nameof(HasHiddenPorts));
        OnPropertyChanged(nameof(ConnectedPortCount));
        OnPropertyChanged(nameof(WaitingPortCount));
        OnPropertyChanged(nameof(HasNoPorts));
        OnPropertyChanged(nameof(EmptyPortsHeadline));
        OnPropertyChanged(nameof(EmptyPortsSubtitle));
        OnPropertyChanged(nameof(FilterButtonText));
        UpdateWatcherActiveState();
    }

    private static string GetPortLabel(PortItemViewModel port)
        => string.IsNullOrWhiteSpace(port.DisplayName) ? port.PortName : port.DisplayName.Trim();

    private static string SuggestDefaultName(SerialDeviceInfo device, DeviceIdentity identity)
    {
        if (!string.IsNullOrWhiteSpace(identity.ChipFamily) &&
            !identity.ChipFamily.Equals("Serial Device", StringComparison.OrdinalIgnoreCase))
        {
            return $"{identity.ChipFamily} ({device.PortName})";
        }

        return device.PortName;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _mcpHttpServer.StatusChanged -= OnMcpStatusChanged;
        _mcpHttpServer.Dispose();
        _leaseCoordinator.LeasesChanged -= OnLeasesChanged;
        _flasherWatcher.Dispose();
        _namedPipeServer.Dispose();
        _terminalEngine.LineCompleted -= OnEngineLineCompleted;
        if (_sessionLogger.IsLogging)
        {
            _sessionLogger.Stop(_terminalEngine.GetAllLinesSnapshot());
        }

        _sessionLogger.Dispose();
        _sessionManager.DataReceived -= OnSerialDataReceived;
        _sessionManager.StateChanged -= OnSerialStateChanged;
        _sessionManager.FramingErrorReceived -= OnSerialFramingError;
        _sessionManager.Dispose();
    }
}
