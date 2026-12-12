using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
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

    private List<DetectedSerialDevice> _allDetectedDevices = [];
    private CancellationTokenSource? _simulationCts;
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
    private bool _isSimulating;

    public int DetectedPortCount => Ports.Count;
    public int TotalDetectedPortCount => _allDetectedDevices.Count;
    public int HiddenPortCount => Math.Max(0, TotalDetectedPortCount - DetectedPortCount);
    public bool HasHiddenPorts => HiddenPortCount > 0;
    public int ConnectedPortCount => Ports.Count(p => p.IsConnected);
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
    public string SimulateButtonText => IsSimulating ? "Stop Sim" : "Simulate";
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
            port.SetConnectionState(args.State, args.Message);

            if (args.State == SerialConnectionState.Error)
            {
                _terminalEngine.CloseActiveLine(port.StableId);
                _terminalEngine.AppendSystemNote(
                    port.StableId,
                    GetPortLabel(port),
                    port.ColorHex,
                    $"[!] {args.Message}",
                    DateTimeOffset.Now);

                StatusMessage = args.Message ?? $"Error on {port.PortName}";
            }
            else if (args.State == SerialConnectionState.Disconnected)
            {
                _terminalEngine.CloseActiveLine(port.StableId);
            }
        }
        else if (args.State != SerialConnectionState.Connected)
        {
            _terminalEngine.CloseActiveLine(args.DeviceId);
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

    [RelayCommand]
    private void ToggleSimulation()
    {
        if (IsSimulating)
        {
            StopSimulation();
            StatusMessage = "Simulation stopped";
        }
        else
        {
            StartSimulation();
            StatusMessage = "Streaming two overlapping simulated microcontrollers (character-by-character)...";
        }
    }

    private void StartSimulation()
    {
        StopSimulation();
        _simulationCts = new CancellationTokenSource();
        var token = _simulationCts.Token;
        IsSimulating = true;
        OnPropertyChanged(nameof(SimulateButtonText));

        _ = Task.Run(() => RunOverlapSimulationAsync(token), CancellationToken.None);
    }

    private void StopSimulation()
    {
        if (_simulationCts is not null)
        {
            try { _simulationCts.Cancel(); } catch { }
            _simulationCts.Dispose();
            _simulationCts = null;
        }

        if (IsSimulating)
        {
            IsSimulating = false;
            OnPropertyChanged(nameof(SimulateButtonText));
        }
    }

    private async Task RunOverlapSimulationAsync(CancellationToken token)
    {
        var gwMeta = new PortStreamMetadata("sim-gw", "Sim-GW", "#60A5FA", SerialLineEndingMode.CrLfOrLf);
        var nodeMeta = new PortStreamMetadata("sim-node", "Sim-Node", "#FBBF24", SerialLineEndingMode.CrLfOrLf);

        var exchanges = new (string GwMsg, string NodeMsg)[]
        {
            ("TX ping seq=101 -> awaiting ACK from 0x02\r\n", "RX <- 0x01 ping seq=101 RSSI=-56dBm SNR=9.2 -> sending ACK\r\n"),
            ("RX ACK seq=101 ok (rtt=14ms) | queue=0\r\n", "SLEEP entering deep-sleep for 500ms (Vbat=3.94V)\r\n"),
            ("SYNC beacon epoch=4821 ch=915.2MHz sf=7\r\n", "WAKE sensor temp=23.6C hum=47.8% -> TX telemetry\r\n")
        };

        var seq = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var (gwText, nodeText) = exchanges[seq % exchanges.Length];
                seq++;

                // Stream both microcontrollers concurrently character-by-character with overlapping windows
                var gwTask = StreamCharsAsync(gwText, gwMeta, initialDelayMs: 0, charDelayMs: 28, token);
                var nodeTask = StreamCharsAsync(nodeText, nodeMeta, initialDelayMs: 140, charDelayMs: 22, token);

                await Task.WhenAll(gwTask, nodeTask).ConfigureAwait(false);
                await Task.Delay(550, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop
        }
        finally
        {
            _terminalEngine.CloseActiveLine(gwMeta.DeviceId);
            _terminalEngine.CloseActiveLine(nodeMeta.DeviceId);
        }
    }

    private async Task StreamCharsAsync(
        string message,
        PortStreamMetadata metadata,
        int initialDelayMs,
        int charDelayMs,
        CancellationToken token)
    {
        if (initialDelayMs > 0)
        {
            await Task.Delay(initialDelayMs, token).ConfigureAwait(false);
        }

        foreach (var ch in message)
        {
            token.ThrowIfCancellationRequested();
            var bytes = Encoding.UTF8.GetBytes([ch]);
            _terminalEngine.IngestBytes(bytes, DateTimeOffset.Now, metadata);
            await Task.Delay(charDelayMs, token).ConfigureAwait(false);
        }
    }

    private void RebuildVisiblePorts()
    {
        var existingById = Ports.ToDictionary(p => p.StableId, StringComparer.OrdinalIgnoreCase);
        var updatedList = new List<PortItemViewModel>(_allDetectedDevices.Count);
        var visibleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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

            visibleIds.Add(identity.StableId);

            if (existingById.TryGetValue(identity.StableId, out var existingVm))
            {
                existingVm.UpdateHardwareSnapshot(device, identity);
                _profilesById[identity.StableId] = existingVm.ToProfile();
                UpdateStreamMetadata(existingVm);
                SyncSessionStateForPort(existingVm);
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
            UpdateStreamMetadata(vm);
            SyncSessionStateForPort(vm);
            updatedList.Add(vm);
        }

        // Disconnect any port that was unplugged or newly hidden by filter rules
        foreach (var removed in existingById.Values)
        {
            if (!visibleIds.Contains(removed.StableId))
            {
                _sessionManager.Disconnect(removed.StableId);
                _terminalEngine.CloseActiveLine(removed.StableId);
            }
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

        UpdateCounters();
        StatusMessage = HiddenPortCount > 0
            ? $"Showing {Ports.Count} COM port(s) ({HiddenPortCount} hidden) • {ConnectedPortCount} connected"
            : $"Detected {Ports.Count} COM port(s) • {ConnectedPortCount} connected";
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

        SyncSessionStateForPort(port);
        PersistProfiles();
        UpdateCounters();
    }

    private void SyncSessionStateForPort(PortItemViewModel port)
    {
        if (port.IsEnabled)
        {
            var ok = _sessionManager.Connect(port.StableId, port.PortName, port.Settings with { BaudRate = port.BaudRate }, out var err);
            if (ok)
            {
                port.SetConnectionState(SerialConnectionState.Connected);
                StatusMessage = $"Connected to {GetPortLabel(port)} ({port.PortName} @ {port.BaudRate} {port.FramingSummary})";
            }
            else
            {
                port.SetConnectionState(SerialConnectionState.Error, err);
                StatusMessage = err ?? $"Failed to open {port.PortName}";
            }
        }
        else
        {
            _sessionManager.Disconnect(port.StableId);
            _terminalEngine.CloseActiveLine(port.StableId);
            port.SetConnectionState(SerialConnectionState.Disconnected);
            StatusMessage = $"Disconnected {GetPortLabel(port)} ({port.PortName})";
        }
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
        OnPropertyChanged(nameof(TotalDetectedPortCount));
        OnPropertyChanged(nameof(HiddenPortCount));
        OnPropertyChanged(nameof(HasHiddenPorts));
        OnPropertyChanged(nameof(ConnectedPortCount));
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
        StopSimulation();
        _sessionManager.DataReceived -= OnSerialDataReceived;
        _sessionManager.StateChanged -= OnSerialStateChanged;
        _sessionManager.Dispose();
    }
}
