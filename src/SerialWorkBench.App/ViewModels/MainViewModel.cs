using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialWorkBench.Core.Filtering;
using SerialWorkBench.Core.Identity;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Persistence;
using SerialWorkBench.Core.Terminal;
using SerialWorkBench.Hardware.Discovery;
using SerialWorkBench.Hardware.Serial;

namespace SerialWorkBench.App.ViewModels;

public sealed record DetectedSerialDevice(SerialDeviceInfo DeviceInfo, DeviceIdentity Identity);

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly ISerialPortEnumerator _enumerator;
    private readonly IDeviceProfileStore _profileStore;
    private readonly IFilterConfigStore _filterStore;
    private readonly ISerialSessionManager _sessionManager;
    private readonly InterleavedTerminalEngine _terminalEngine;
    private readonly Dictionary<string, DeviceProfile> _profilesById;
    private readonly ConcurrentDictionary<string, PortStreamMetadata> _streamMetadataById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<long, TerminalLineViewModel> _terminalLinesById = new();
    private readonly Dictionary<string, string> _awaitingReconnectPreviousPort = new(StringComparer.OrdinalIgnoreCase);

    private List<DetectedSerialDevice> _allDetectedDevices = [];
    private bool _disposed;

    public event Action<PortItemViewModel>? OpenPortSettingsRequested;
    public event Action? OpenFilterSettingsRequested;
    public event EventHandler? DetectedDevicesChanged;
    public event EventHandler? TerminalLinesAppended;
    public event Action<SerialPortStateChangedEventArgs>? PortStateChangedReceived;

    public DeviceFilterConfiguration FilterConfiguration { get; private set; }
    public IReadOnlyList<DetectedSerialDevice> AllDetectedDevices => _allDetectedDevices;

    public ObservableCollection<PortItemViewModel> Ports { get; } = [];
    public ObservableCollection<TerminalLineViewModel> TerminalLines { get; } = [];

    [ObservableProperty]
    private string _statusMessage = "Ready";

    [ObservableProperty]
    private string _hotPlugStatus = "Hot-plug active";

    [ObservableProperty]
    private bool _autoScrollEnabled = true;

    [ObservableProperty]
    private bool _isAllPaused;

    public int DetectedPortCount => Ports.Count(p => p.IsPresent);
    public int OfflinePortCount => Ports.Count(p => !p.IsPresent);
    public int TotalDetectedPortCount => _allDetectedDevices.Count;
    public int HiddenPortCount => Math.Max(0, TotalDetectedPortCount - DetectedPortCount);
    public bool HasHiddenPorts => HiddenPortCount > 0;
    public int ConnectedPortCount => Ports.Count(p => p.IsConnected);
    public int WaitingPortCount => Ports.Count(p => p.IsWaitingBadgeVisible);
    public int TerminalLineCount => TerminalLines.Count;
    public bool HasTerminalLines => TerminalLines.Count > 0;
    public bool HasNoPorts => Ports.Count == 0;
    public string EmptyPortsHeadline => HasHiddenPorts ? "All detected ports are filtered out" : "No COM ports detected";
    public string EmptyPortsSubtitle => HasHiddenPorts
        ? $"{HiddenPortCount} COM device(s) are currently hidden by your filter rules. Open Filter Settings to adjust visibility."
        : "Plug in a USB microcontroller or serial adapter — it will appear here automatically.";
    public string FilterButtonText => HasHiddenPorts
        ? $"Filter Settings... ({HiddenPortCount} hidden)"
        : "Filter Settings...";
    public string PauseAllButtonText => IsAllPaused ? "Resume" : "Pause All";
    public string PauseAllTooltip => IsAllPaused
        ? "Resume listening on all enabled COM ports"
        : "Temporarily release all COM ports (useful while flashing firmware in PlatformIO)";
    public string LineGuardLabel => $"Receive-Only • Guard: {_terminalEngine.MaxLineLength} chars";
    public string ProfileStorePath => _profileStore.FilePath;
    public string FilterStorePath => _filterStore.FilePath;

    public MainViewModel(
        ISerialPortEnumerator enumerator,
        IDeviceProfileStore profileStore,
        IFilterConfigStore filterStore,
        ISerialSessionManager sessionManager)
    {
        _enumerator = enumerator;
        _profileStore = profileStore;
        _filterStore = filterStore;
        _sessionManager = sessionManager;
        _terminalEngine = new InterleavedTerminalEngine(
            maxLineLength: InterleavedTerminalEngine.DefaultMaxLineLength,
            maxScrollbackLines: InterleavedTerminalEngine.DefaultMaxScrollbackLines);

        _profilesById = new Dictionary<string, DeviceProfile>(_profileStore.LoadAll(), StringComparer.OrdinalIgnoreCase);
        FilterConfiguration = _filterStore.Load();

        _sessionManager.DataReceived += OnSerialDataReceived;
        _sessionManager.StateChanged += OnSerialStateChanged;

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

    /// <summary>
    /// Returns compatible offline saved profiles (same VID:PID or chip family) that can be adopted
    /// onto a live device (e.g. a CH340 moved to a new physical USB port).
    /// </summary>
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

    /// <summary>
    /// Migrates an offline saved profile's alias, color, and serial settings onto an online device
    /// and removes the old offline profile entry.
    /// </summary>
    public void AdoptOfflineProfile(PortItemViewModel targetPort, DeviceProfile sourceOfflineProfile)
    {
        if (!targetPort.IsPresent || targetPort.DeviceInfo is null)
        {
            return;
        }

        var adopted = DeviceProfileMatcher.AdoptProfile(sourceOfflineProfile, targetPort.DeviceInfo, targetPort.Identity);

        // Remove old offline entry and replace target's profile
        _profilesById.Remove(sourceOfflineProfile.StableId);
        _awaitingReconnectPreviousPort.Remove(sourceOfflineProfile.StableId);
        _profilesById[targetPort.StableId] = adopted;

        targetPort.ApplyAdoptedProfile(adopted);
        PersistProfiles();
        RebuildVisiblePorts();

        StatusMessage = $"Adopted profile '{adopted.DisplayName}' onto {targetPort.PortName}";
    }

    /// <summary>
    /// Periodic 1-second UI-thread tick that gently retries connecting any online ports waiting
    /// for auto-reconnect (e.g. during USB driver enumeration or transient busy windows).
    /// </summary>
    public void RetryPendingReconnects()
    {
        if (IsAllPaused)
        {
            return;
        }

        var anyChanged = false;
        foreach (var port in Ports)
        {
            if (!port.IsPresent || !port.IsEnabled || !port.Settings.AutoReconnect || port.IsConnected)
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

    /// <summary>
    /// Called on the UI thread at ~30 Hz by MainWindow to apply coalesced terminal updates.
    /// </summary>
    public void FlushTerminalUpdates()
    {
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
            var vm = new TerminalLineViewModel(added);
            TerminalLines.Add(vm);
            _terminalLinesById[added.LineId] = vm;
            appendedAny = true;
        }

        if (appendedAny || delta.WasCleared || delta.TrimmedFromTopCount > 0 || hadLinesBefore != (TerminalLines.Count > 0))
        {
            OnPropertyChanged(nameof(TerminalLineCount));
            OnPropertyChanged(nameof(HasTerminalLines));
        }

        if (appendedAny)
        {
            TerminalLinesAppended?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Marshaled onto the UI thread by MainWindow when a background serial session changes state.
    /// </summary>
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
                        AppendPortNote(port, $"[~] {args.Message} — waiting to auto-reconnect...");
                    }

                    StatusMessage = $"Waiting to auto-reconnect {GetPortLabel(port)}...";
                }
                else
                {
                    port.SetConnectionState(SerialConnectionState.Error, args.Message);
                    AppendPortNote(port, $"[!] {args.Message}");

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

    private void RebuildVisiblePorts()
    {
        var existingById = Ports.ToDictionary(p => p.StableId, StringComparer.OrdinalIgnoreCase);
        var onlineList = new List<PortItemViewModel>(_allDetectedDevices.Count);
        var allDetectedIds = new HashSet<string>(
            _allDetectedDevices.Select(d => d.Identity.StableId),
            StringComparer.OrdinalIgnoreCase);
        var visibleOnlineIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var anyProfileChanged = false;

        foreach (var entry in _allDetectedDevices)
        {
            var device = entry.DeviceInfo;
            var identity = entry.Identity;
            var decision = DeviceFilterEvaluator.Evaluate(device, identity, FilterConfiguration);

            if (!decision.IsVisible)
            {
                // If it was previously open before being filtered out, cleanly close it
                if (_sessionManager.GetState(identity.StableId) == SerialConnectionState.Connected)
                {
                    _sessionManager.Disconnect(identity.StableId);
                    _terminalEngine.CloseActiveLine(identity.StableId);
                    if (existingById.TryGetValue(identity.StableId, out var hiddenVm))
                    {
                        AppendPortNote(hiddenVm, $"[-] Disconnected ({device.PortName} — hidden by filter)");
                    }
                }
                else
                {
                    _sessionManager.Disconnect(identity.StableId);
                    _terminalEngine.CloseActiveLine(identity.StableId);
                }

                _awaitingReconnectPreviousPort.Remove(identity.StableId);
                continue;
            }

            visibleOnlineIds.Add(identity.StableId);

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
                    Settings = new SerialPortSettings(),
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
            vm.SetPaused(IsAllPaused);
            UpdateStreamMetadata(vm);
            if (vm.IsEnabled && !IsAllPaused)
            {
                TryConnectPort(vm, isRetryAttempt: false);
            }

            onlineList.Add(vm);
        }

        // Build offline remembered cards for unplugged non-filtered profiles
        var offlineList = new List<PortItemViewModel>();
        foreach (var profile in _profilesById.Values.OrderByDescending(p => p.IsEnabled).ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            // Skip if currently detected (whether visible or filtered out)
            if (allDetectedIds.Contains(profile.StableId))
            {
                continue;
            }

            // Skip offline profiles that are hidden by filter rules or per-device overrides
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
                            AppendPortNote(existingVm, $"[~] {lastPort} unplugged — waiting to auto-reconnect...");
                        }
                    }
                    else if (wasOnline && existingVm.IsEnabled)
                    {
                        AppendPortNote(existingVm, $"[-] Disconnected ({lastPort} unplugged)");
                    }
                }

                existingVm.SetPaused(IsAllPaused);
                offlineList.Add(existingVm);
            }
            else
            {
                var offlineVm = PortItemViewModel.CreateOffline(profile, OnPortModified, OnOpenPortSettings, OnForgetPort);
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

        // Live-update existing terminal lines if user renamed or recolored this port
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
        _profilesById.Remove(port.StableId);
        Ports.Remove(port);
        PersistProfiles();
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
            _sessionManager.Disconnect(port.StableId);
            _terminalEngine.CloseActiveLine(port.StableId);
            _awaitingReconnectPreviousPort.Remove(port.StableId);
            port.SetRetrying(false);
            port.SetConnectionState(SerialConnectionState.Disconnected);

            if (wasConnected)
            {
                AppendPortNote(port, $"[-] Disconnected ({port.PortName})");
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

        var wasConnected = port.IsConnected && _sessionManager.GetState(port.StableId) == SerialConnectionState.Connected;
        var settings = port.Settings with { BaudRate = port.BaudRate };
        var ok = _sessionManager.Connect(port.StableId, port.PortName, settings, out var err);

        if (ok)
        {
            port.SetConnectionState(SerialConnectionState.Connected);

            if (_awaitingReconnectPreviousPort.Remove(port.StableId, out var prevPort))
            {
                var movedNote = !string.IsNullOrWhiteSpace(prevPort) &&
                                !prevPort.Equals(port.PortName, StringComparison.OrdinalIgnoreCase)
                    ? $" (was {prevPort})"
                    : string.Empty;

                AppendPortNote(port, $"[+] Reconnected on {port.PortName}{movedNote} @ {port.BaudRate} {port.FramingSummary}");
                StatusMessage = $"Reconnected {GetPortLabel(port)} on {port.PortName}{movedNote}";
            }
            else if (!wasConnected)
            {
                AppendPortNote(port, $"[+] Connected ({port.PortName} @ {port.BaudRate} {port.FramingSummary})");
                StatusMessage = $"Connected to {GetPortLabel(port)} ({port.PortName} @ {port.BaudRate} {port.FramingSummary})";
            }
            else
            {
                StatusMessage = $"Updated {GetPortLabel(port)} ({port.PortName} @ {port.BaudRate} {port.FramingSummary})";
            }

            return true;
        }

        // Connection failed: if AutoReconnect is ON, enter quiet WAITING retry mode instead of spamming errors
        if (port.Settings.AutoReconnect)
        {
            var isFirstNotice = _awaitingReconnectPreviousPort.TryAdd(port.StableId, port.PortName);
            port.SetRetrying(true, err);

            if (!isRetryAttempt && isFirstNotice && !string.IsNullOrWhiteSpace(err))
            {
                AppendPortNote(port, $"[~] {err} — retrying automatically...");
                StatusMessage = $"{err} (retrying...)";
            }
        }
        else
        {
            port.SetConnectionState(SerialConnectionState.Error, err);
            AppendPortNote(port, $"[!] {err}");
            StatusMessage = err ?? $"Failed to open {port.PortName}";
        }

        return false;
    }

    private void AppendPortNote(PortItemViewModel port, string message)
    {
        _terminalEngine.AppendSystemNote(
            port.StableId,
            GetPortLabel(port),
            port.ColorHex,
            message,
            DateTimeOffset.Now);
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

        _terminalEngine.IngestBytes(e.Data.AsSpan(0, e.Length), e.Timestamp, meta);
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
        _sessionManager.DataReceived -= OnSerialDataReceived;
        _sessionManager.StateChanged -= OnSerialStateChanged;
        _sessionManager.Dispose();
    }
}
