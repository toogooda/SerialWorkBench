using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SerialWorkBench.App.ViewModels;
using SerialWorkBench.App.Views;
using SerialWorkBench.Core.Persistence;
using SerialWorkBench.Core.Serial;
using SerialWorkBench.Core.Terminal;
using SerialWorkBench.Hardware.Discovery;
using SerialWorkBench.Hardware.Serial;
using Wpf.Ui.Controls;

namespace SerialWorkBench.App;

public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _viewModel;
    private readonly WindowsDeviceChangeMonitor _deviceMonitor;
    private readonly DispatcherTimer _terminalFlushTimer;
    private readonly DispatcherTimer _reconnectRetryTimer;
    private readonly DispatcherTimer _dragAutoScrollTimer;
    private HwndSource? _hwndSource;
    private FilterSettingsWindow? _filterWindow;
    private bool _isProgrammaticScroll;
    private bool _isDragSelecting;
    private int _dragAnchorIndex = -1;
    private int _dragCurrentIndex = -1;
    private List<long>? _pendingRestoreSelectedLineIds;
    private long? _pendingAnchorLineId;
    private double? _pendingAnchorViewportY;
    private bool _wasTextFilterActiveBeforeRefresh;
    private string _lastAppliedFilterQuery = string.Empty;

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainViewModel(
            new WindowsSerialPortEnumerator(),
            new JsonDeviceProfileStore(),
            new JsonFilterConfigStore(),
            new JsonAppSettingsStore(),
            new SerialPortSessionManager());

        // Restore persisted window & sidebar dimensions
        Width = _viewModel.AppSettings.WindowWidth;
        Height = _viewModel.AppSettings.WindowHeight;
        SidebarColumn.Width = new GridLength(_viewModel.AppSettings.SidebarWidth);

        _viewModel.OpenPortSettingsRequested += OnOpenPortSettingsRequested;
        _viewModel.OpenFilterSettingsRequested += OnOpenFilterSettingsRequested;
        _viewModel.OpenMcpSettingsRequested += OnOpenMcpSettingsRequested;
        _viewModel.ChooseLogFolderRequested += OnChooseLogFolderRequested;
        _viewModel.TerminalLinesAppended += OnTerminalLinesAppended;
        _viewModel.BeforeTerminalViewFilterApplied += OnBeforeTerminalViewFilterApplied;
        _viewModel.AfterTerminalViewFilterApplied += OnAfterTerminalViewFilterApplied;
        _viewModel.PortStateChangedReceived += OnPortStateChangedReceived;
        _viewModel.LeasesChangedReceived += OnLeasesChangedReceived;
        _viewModel.McpStatusChangedReceived += OnMcpStatusChangedReceived;
        _viewModel.AutoBaudProgressReceived += OnAutoBaudProgressReceived;
        _viewModel.AttachUiInvoker(action => Dispatcher.InvokeAsync(action).Task);

        DataContext = _viewModel;

        _deviceMonitor = new WindowsDeviceChangeMonitor();
        _deviceMonitor.DevicesChanged += OnDevicesChanged;

        // Coalesce incoming serial bursts onto the UI thread at ~30 Hz
        _terminalFlushTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _terminalFlushTimer.Tick += (_, _) => _viewModel.FlushTerminalUpdates();
        _terminalFlushTimer.Start();

        // Gentle 1-second retry loop for WAITING auto-reconnect ports
        _reconnectRetryTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _reconnectRetryTimer.Tick += (_, _) => _viewModel.RetryPendingReconnects();
        _reconnectRetryTimer.Start();

        // Smooth edge auto-scroll timer while drag-selecting lines past viewport edges
        _dragAutoScrollTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(45)
        };
        _dragAutoScrollTimer.Tick += OnDragAutoScrollTick;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);

        var registered = _deviceMonitor.Register(handle);
        _viewModel.HotPlugStatus = registered ? "Hot-plug active" : "Hot-plug fallback";
    }

    protected override void OnClosed(EventArgs e)
    {
        var widthToSave = WindowState == WindowState.Normal ? Width : RestoreBounds.Width;
        var heightToSave = WindowState == WindowState.Normal ? Height : RestoreBounds.Height;
        _viewModel.SaveWindowLayout(SidebarColumn.ActualWidth, widthToSave, heightToSave);

        _terminalFlushTimer.Stop();
        _reconnectRetryTimer.Stop();
        _dragAutoScrollTimer.Stop();
        _viewModel.OpenPortSettingsRequested -= OnOpenPortSettingsRequested;
        _viewModel.OpenFilterSettingsRequested -= OnOpenFilterSettingsRequested;
        _viewModel.OpenMcpSettingsRequested -= OnOpenMcpSettingsRequested;
        _viewModel.ChooseLogFolderRequested -= OnChooseLogFolderRequested;
        _viewModel.TerminalLinesAppended -= OnTerminalLinesAppended;
        _viewModel.BeforeTerminalViewFilterApplied -= OnBeforeTerminalViewFilterApplied;
        _viewModel.AfterTerminalViewFilterApplied -= OnAfterTerminalViewFilterApplied;
        _viewModel.PortStateChangedReceived -= OnPortStateChangedReceived;
        _viewModel.LeasesChangedReceived -= OnLeasesChangedReceived;
        _viewModel.McpStatusChangedReceived -= OnMcpStatusChangedReceived;
        _viewModel.AutoBaudProgressReceived -= OnAutoBaudProgressReceived;
        _deviceMonitor.DevicesChanged -= OnDevicesChanged;
        _hwndSource?.RemoveHook(WndProc);
        _deviceMonitor.Dispose();
        _filterWindow?.Close();
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WindowsDeviceChangeMonitor.WmDeviceChange)
        {
            _deviceMonitor.ProcessWindowMessage(msg, wParam, lParam);
        }

        return IntPtr.Zero;
    }

    private void OnDevicesChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() => _viewModel.RefreshPorts());
    }

    private void OnPortStateChangedReceived(SerialPortStateChangedEventArgs args)
    {
        Dispatcher.BeginInvoke(() => _viewModel.HandlePortStateChangedOnUi(args));
    }

    private void OnLeasesChangedReceived()
    {
        Dispatcher.BeginInvoke(() => _viewModel.ApplyActiveLeasesOnUi());
    }

    private void OnMcpStatusChangedReceived()
    {
        Dispatcher.BeginInvoke(() => _viewModel.RefreshMcpStateOnUi());
    }

    private void OnAutoBaudProgressReceived(string deviceId, AutoBaudAction action, AutoBaudState state, int currentBaudRate)
    {
        Dispatcher.BeginInvoke(() => _viewModel.HandleAutoBaudProgressOnUi(deviceId, action, state, currentBaudRate));
    }

    private void OnTerminalLinesAppended(object? sender, EventArgs e)
    {
        if (!_viewModel.AutoScrollEnabled || TerminalListBox.Items.Count == 0)
        {
            return;
        }

        var scrollViewer = FindVisualChild<ScrollViewer>(TerminalListBox);
        if (scrollViewer is not null)
        {
            _isProgrammaticScroll = true;
            scrollViewer.ScrollToEnd();
            _isProgrammaticScroll = false;
        }
        else
        {
            TerminalListBox.ScrollIntoView(TerminalListBox.Items[^1]);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.F)
            {
                FilterTextBox.Focus();
                FilterTextBox.SelectAll();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.C &&
                Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase &&
                TerminalListBox.SelectedItems.Count > 0)
            {
                CopySelectedLines();
                e.Handled = true;
                return;
            }

            if (e.Key is Key.OemPlus or Key.Add)
            {
                _viewModel.ZoomInCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (e.Key is Key.OemMinus or Key.Subtract)
            {
                _viewModel.ZoomOutCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (e.Key is Key.D0 or Key.NumPad0)
            {
                _viewModel.ResetZoomCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Escape && !string.IsNullOrEmpty(_viewModel.FilterText))
        {
            _viewModel.FilterText = string.Empty;
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void PortMuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PortItemViewModel port })
        {
            var solo = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            _viewModel.TogglePortVisualMute(port, soloRequested: solo);
        }
    }

    private void TerminalListBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Delta > 0)
            {
                _viewModel.ZoomInCommand.Execute(null);
            }
            else if (e.Delta < 0)
            {
                _viewModel.ZoomOutCommand.Execute(null);
            }

            e.Handled = true;
        }
    }

    private void TerminalListBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isProgrammaticScroll)
        {
            return;
        }

        if (Math.Abs(e.VerticalChange) < 0.1 || e.ExtentHeightChange != 0)
        {
            return;
        }

        var atBottom = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 24.0;
        if (!atBottom && _viewModel.AutoScrollEnabled)
        {
            _viewModel.AutoScrollEnabled = false;
        }
        else if (atBottom && !_viewModel.AutoScrollEnabled)
        {
            _viewModel.AutoScrollEnabled = true;
        }
    }

    private void TerminalListBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CopySelectedLines();
            e.Handled = true;
        }
    }

    private void TerminalListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var origin = e.OriginalSource as DependencyObject;
        if (FindVisualAncestor<System.Windows.Controls.Primitives.ScrollBar>(origin) is not null)
        {
            return;
        }

        var itemContainer = FindVisualAncestor<ListBoxItem>(origin);
        if (itemContainer is null)
        {
            return;
        }

        var index = TerminalListBox.ItemContainerGenerator.IndexFromContainer(itemContainer);
        if (index < 0 && itemContainer.DataContext is not null)
        {
            index = TerminalListBox.Items.IndexOf(itemContainer.DataContext);
        }

        if (index < 0)
        {
            return;
        }

        // Pause Auto-Scroll when the user explicitly clicks/highlights a line so live bursts don't yank it away
        if (_viewModel.AutoScrollEnabled)
        {
            _viewModel.AutoScrollEnabled = false;
        }

        // Let native ListBox Extended selection handle Ctrl+Click individual toggles
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            _dragAnchorIndex = index;
            _dragCurrentIndex = index;
            return;
        }

        // Support Shift+Click cleanly from the last anchor index (works even after filter clears)
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) &&
            _dragAnchorIndex >= 0 &&
            _dragAnchorIndex < TerminalListBox.Items.Count)
        {
            SelectContiguousRange(_dragAnchorIndex, index);
            itemContainer.Focus();
            e.Handled = true;
            return;
        }

        TerminalListBox.SelectedItems.Clear();
        TerminalListBox.SelectedItem = TerminalListBox.Items[index];
        itemContainer.Focus();

        _isDragSelecting = true;
        _dragAnchorIndex = index;
        _dragCurrentIndex = index;
        TerminalListBox.CaptureMouse();
        _dragAutoScrollTimer.Start();
        e.Handled = true;
    }

    private void TerminalListBox_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragSelecting)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDragSelection();
            return;
        }

        UpdateDragSelectionAtPointer(e.GetPosition(TerminalListBox));
    }

    private void TerminalListBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDragSelecting)
        {
            EndDragSelection();
        }
    }

    private void TerminalListBox_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDragSelecting)
        {
            EndDragSelection();
        }
    }

    private void OnDragAutoScrollTick(object? sender, EventArgs e)
    {
        if (!_isDragSelecting)
        {
            _dragAutoScrollTimer.Stop();
            return;
        }

        if (Mouse.LeftButton != MouseButtonState.Pressed)
        {
            EndDragSelection();
            return;
        }

        var scrollViewer = FindVisualChild<ScrollViewer>(TerminalListBox);
        if (scrollViewer is null || scrollViewer.ViewportHeight <= 0)
        {
            return;
        }

        var posInScroll = Mouse.GetPosition(scrollViewer);
        const double edgeZone = 16.0;
        double delta = 0;

        if (posInScroll.Y < edgeZone)
        {
            var overshoot = edgeZone - posInScroll.Y;
            delta = -Math.Clamp(16.0 + overshoot * 0.45, 16.0, 64.0);
        }
        else if (posInScroll.Y > scrollViewer.ViewportHeight - edgeZone)
        {
            var overshoot = posInScroll.Y - (scrollViewer.ViewportHeight - edgeZone);
            delta = Math.Clamp(16.0 + overshoot * 0.45, 16.0, 64.0);
        }

        if (Math.Abs(delta) > 0.1)
        {
            var nextOffset = Math.Clamp(scrollViewer.VerticalOffset + delta, 0.0, scrollViewer.ScrollableHeight);
            if (Math.Abs(nextOffset - scrollViewer.VerticalOffset) > 0.1)
            {
                _isProgrammaticScroll = true;
                try
                {
                    scrollViewer.ScrollToVerticalOffset(nextOffset);
                    TerminalListBox.UpdateLayout();
                }
                finally
                {
                    _isProgrammaticScroll = false;
                }
            }

            UpdateDragSelectionAtPointer(Mouse.GetPosition(TerminalListBox));
        }
    }

    private void UpdateDragSelectionAtPointer(Point pointerInListBox)
    {
        if (_dragAnchorIndex < 0 || TerminalListBox.Items.Count == 0)
        {
            return;
        }

        var targetIndex = ResolveLineIndexAtPoint(pointerInListBox);
        if (targetIndex < 0)
        {
            return;
        }

        SelectContiguousRange(_dragAnchorIndex, targetIndex);
    }

    private int ResolveLineIndexAtPoint(Point pointerInListBox)
    {
        var presenter = FindVisualChild<ScrollContentPresenter>(TerminalListBox);
        if (presenter is null || presenter.ActualHeight <= 0 || presenter.ActualWidth <= 0)
        {
            return -1;
        }

        var pointerInPresenter = TerminalListBox.TranslatePoint(pointerInListBox, presenter);
        var clampedX = Math.Clamp(pointerInPresenter.X, 12.0, Math.Max(12.0, presenter.ActualWidth - 12.0));
        var clampedY = Math.Clamp(pointerInPresenter.Y, 2.0, Math.Max(2.0, presenter.ActualHeight - 2.0));

        var hitResult = VisualTreeHelper.HitTest(presenter, new Point(clampedX, clampedY));
        var container = FindVisualAncestor<ListBoxItem>(hitResult?.VisualHit);
        if (container is not null)
        {
            var idx = TerminalListBox.ItemContainerGenerator.IndexFromContainer(container);
            if (idx >= 0)
            {
                return idx;
            }
        }

        // Fallback when pointer is above/below rendered rows (e.g. empty area at bottom of short list)
        if (pointerInPresenter.Y <= 0)
        {
            return 0;
        }

        return TerminalListBox.Items.Count - 1;
    }

    private void SelectContiguousRange(int anchorIndex, int targetIndex)
    {
        var count = TerminalListBox.Items.Count;
        if (count == 0)
        {
            return;
        }

        anchorIndex = Math.Clamp(anchorIndex, 0, count - 1);
        targetIndex = Math.Clamp(targetIndex, 0, count - 1);

        if (targetIndex == _dragCurrentIndex && TerminalListBox.SelectedItems.Count > 0)
        {
            return;
        }

        _dragCurrentIndex = targetIndex;

        var start = Math.Min(anchorIndex, targetIndex);
        var end = Math.Max(anchorIndex, targetIndex);

        var desired = new HashSet<object>();
        for (var i = start; i <= end; i++)
        {
            desired.Add(TerminalListBox.Items[i]);
        }

        for (var i = TerminalListBox.SelectedItems.Count - 1; i >= 0; i--)
        {
            var existing = TerminalListBox.SelectedItems[i];
            if (existing is not null && !desired.Contains(existing))
            {
                TerminalListBox.SelectedItems.RemoveAt(i);
            }
        }

        for (var i = start; i <= end; i++)
        {
            var item = TerminalListBox.Items[i];
            if (!TerminalListBox.SelectedItems.Contains(item))
            {
                TerminalListBox.SelectedItems.Add(item);
            }
        }
    }

    private void EndDragSelection()
    {
        _isDragSelecting = false;
        _dragAutoScrollTimer.Stop();
        if (Mouse.Captured == TerminalListBox)
        {
            TerminalListBox.ReleaseMouseCapture();
        }
    }

    private void OnBeforeTerminalViewFilterApplied(object? sender, EventArgs e)
    {
        _pendingRestoreSelectedLineIds = null;
        _pendingAnchorLineId = null;
        _pendingAnchorViewportY = null;
        _wasTextFilterActiveBeforeRefresh = !string.IsNullOrEmpty(_lastAppliedFilterQuery);

        if (TerminalListBox.SelectedItems.Count == 0)
        {
            return;
        }

        var selectedLines = TerminalListBox.SelectedItems
            .OfType<TerminalLineViewModel>()
            .OrderBy(l => l.LineId)
            .ToList();

        if (selectedLines.Count == 0)
        {
            return;
        }

        _pendingRestoreSelectedLineIds = selectedLines.Select(l => l.LineId).ToList();

        var anchor = TerminalListBox.SelectedItem as TerminalLineViewModel ?? selectedLines[0];
        _pendingAnchorLineId = anchor.LineId;

        var scrollViewer = FindVisualChild<ScrollViewer>(TerminalListBox);
        var container = TerminalListBox.ItemContainerGenerator.ContainerFromItem(anchor) as ListBoxItem;
        if (scrollViewer is not null && container is not null && container.IsVisible && scrollViewer.ViewportHeight > 0)
        {
            var y = container.TranslatePoint(new Point(0, 0), scrollViewer).Y;
            if (y >= -container.ActualHeight && y <= scrollViewer.ViewportHeight)
            {
                _pendingAnchorViewportY = y;
            }
        }
    }

    private void OnAfterTerminalViewFilterApplied(object? sender, EventArgs e)
    {
        var previousFilterWasActive = _wasTextFilterActiveBeforeRefresh;
        var currentFilterQuery = _viewModel.ActiveFilterQuery;
        _lastAppliedFilterQuery = currentFilterQuery;

        var restoreIds = _pendingRestoreSelectedLineIds;
        var anchorLineId = _pendingAnchorLineId;
        var preferredViewportY = _pendingAnchorViewportY;

        _pendingRestoreSelectedLineIds = null;
        _pendingAnchorLineId = null;
        _pendingAnchorViewportY = null;
        _wasTextFilterActiveBeforeRefresh = false;

        if (restoreIds is null || restoreIds.Count == 0)
        {
            return;
        }

        var idSet = new HashSet<long>(restoreIds);
        var surviving = new List<TerminalLineViewModel>(restoreIds.Count);
        TerminalLineViewModel? anchorItem = null;

        foreach (var item in TerminalListBox.Items)
        {
            if (item is TerminalLineViewModel line && idSet.Contains(line.LineId))
            {
                surviving.Add(line);
                if (anchorLineId.HasValue && line.LineId == anchorLineId.Value)
                {
                    anchorItem = line;
                }
            }
        }

        if (surviving.Count == 0)
        {
            return;
        }

        anchorItem ??= surviving[0];

        TerminalListBox.SelectedItems.Clear();
        TerminalListBox.SelectedItem = anchorItem;
        foreach (var line in surviving)
        {
            if (!ReferenceEquals(line, anchorItem))
            {
                TerminalListBox.SelectedItems.Add(line);
            }
        }

        _dragAnchorIndex = TerminalListBox.Items.IndexOf(anchorItem);
        _dragCurrentIndex = _dragAnchorIndex;

        // Keep the anchored selection on-screen rather than letting Auto-Scroll jump back to bottom
        _viewModel.AutoScrollEnabled = false;

        // When clearing a text filter, center the selected row in context; on visibility toggle, preserve its Y offset
        var clearedTextFilter = previousFilterWasActive && string.IsNullOrEmpty(currentFilterQuery);
        double? targetY = clearedTextFilter ? null : preferredViewportY;

        ScrollItemIntoViewAtOffset(anchorItem, targetY);

        // Second pass after layout settles to guarantee accuracy with VirtualizingStackPanel pixel scrolling
        var capturedAnchor = anchorItem;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (TerminalListBox.SelectedItems.Contains(capturedAnchor))
            {
                ScrollItemIntoViewAtOffset(capturedAnchor, targetY);
            }
        });
    }

    private void ScrollItemIntoViewAtOffset(TerminalLineViewModel item, double? preferredViewportY)
    {
        if (!TerminalListBox.Items.Contains(item))
        {
            return;
        }

        var scrollViewer = FindVisualChild<ScrollViewer>(TerminalListBox);
        _isProgrammaticScroll = true;
        try
        {
            TerminalListBox.UpdateLayout();
            TerminalListBox.ScrollIntoView(item);
            TerminalListBox.UpdateLayout();

            if (scrollViewer is null || scrollViewer.ViewportHeight <= 0)
            {
                return;
            }

            var container = TerminalListBox.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem;
            if (container is null)
            {
                return;
            }

            var relativeTop = container.TranslatePoint(new Point(0, 0), scrollViewer).Y;
            var fallbackCenterY = scrollViewer.ViewportHeight * 0.4;
            var rawDesiredY = preferredViewportY ?? fallbackCenterY;
            var maxSafeY = Math.Max(24.0, scrollViewer.ViewportHeight - container.ActualHeight - 24.0);
            var desiredY = Math.Clamp(rawDesiredY, 24.0, maxSafeY);

            var delta = relativeTop - desiredY;
            if (Math.Abs(delta) > 1.0)
            {
                var nextOffset = Math.Clamp(scrollViewer.VerticalOffset + delta, 0.0, scrollViewer.ScrollableHeight);
                scrollViewer.ScrollToVerticalOffset(nextOffset);
                TerminalListBox.UpdateLayout();
            }
        }
        finally
        {
            _isProgrammaticScroll = false;
        }
    }

    private void CopySelectedMenuItem_Click(object sender, RoutedEventArgs e)
        => CopySelectedLines();

    private void CopyAllVisibleMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var snapshots = _viewModel.GetVisibleSnapshots();
        if (snapshots.Count == 0)
        {
            return;
        }

        var text = TerminalLogExporter.FormatAsLog(snapshots, _viewModel.TimestampMode);
        Clipboard.SetText(text);
        _viewModel.StatusMessage = $"Copied {snapshots.Count:N0} visible line(s) to clipboard";
    }

    private void CopySelectedLines()
    {
        if (TerminalListBox.SelectedItems.Count == 0)
        {
            return;
        }

        var lines = TerminalListBox.SelectedItems
            .OfType<TerminalLineViewModel>()
            .OrderBy(l => l.LineId)
            .Select(l => l.ToPlainTextLine());

        Clipboard.SetText(string.Join(Environment.NewLine, lines));
        _viewModel.StatusMessage = $"Copied {TerminalListBox.SelectedItems.Count} line(s) to clipboard";
    }

    private void OnChooseLogFolderRequested()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose SerialWorkBench Log Folder",
            InitialDirectory = System.IO.Directory.Exists(_viewModel.LogDirectory)
                ? _viewModel.LogDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _viewModel.SetLogDirectory(dialog.FolderName);
        }
    }

    private void OnOpenPortSettingsRequested(PortItemViewModel port)
    {
        var compatibleOffline = _viewModel.GetCompatibleOfflineProfilesFor(port);
        var settingsVm = new PortSettingsViewModel(port, compatibleOffline);
        var dialog = new PortSettingsWindow(settingsVm)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            if (settingsVm.AdoptedOfflineProfile is not null)
            {
                _viewModel.AdoptOfflineProfile(port, settingsVm.AdoptedOfflineProfile);
            }
            else
            {
                port.ApplySettings(settingsVm.BuildSettings());
            }
        }
    }

    private void OnOpenMcpSettingsRequested()
    {
        var vm = new McpSettingsViewModel(_viewModel);
        var dialog = new McpSettingsWindow(vm)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private void OnOpenFilterSettingsRequested()
    {
        if (_filterWindow is not null)
        {
            if (_filterWindow.WindowState == WindowState.Minimized)
            {
                _filterWindow.WindowState = WindowState.Normal;
            }

            _filterWindow.Activate();
            return;
        }

        var vm = new FilterSettingsViewModel(_viewModel);
        _filterWindow = new FilterSettingsWindow(vm)
        {
            Owner = this
        };
        _filterWindow.Closed += (_, _) => _filterWindow = null;
        _filterWindow.Show();
    }

    private void PortNameTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is System.Windows.Controls.TextBox textBox)
        {
            textBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private static T? FindVisualAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T typed)
            {
                return typed;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
            {
                return typed;
            }

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
