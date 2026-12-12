using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SerialWorkBench.App.ViewModels;
using SerialWorkBench.App.Views;
using SerialWorkBench.Core.Persistence;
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
    private HwndSource? _hwndSource;
    private FilterSettingsWindow? _filterWindow;
    private bool _isProgrammaticScroll;

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainViewModel(
            new WindowsSerialPortEnumerator(),
            new JsonDeviceProfileStore(),
            new JsonFilterConfigStore(),
            new SerialPortSessionManager());

        _viewModel.OpenPortSettingsRequested += OnOpenPortSettingsRequested;
        _viewModel.OpenFilterSettingsRequested += OnOpenFilterSettingsRequested;
        _viewModel.TerminalLinesAppended += OnTerminalLinesAppended;
        _viewModel.PortStateChangedReceived += OnPortStateChangedReceived;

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

        // Gentle 1-second retry loop for WAITING auto-reconnect ports (handles USB driver init / flash release)
        _reconnectRetryTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _reconnectRetryTimer.Tick += (_, _) => _viewModel.RetryPendingReconnects();
        _reconnectRetryTimer.Start();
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
        _terminalFlushTimer.Stop();
        _reconnectRetryTimer.Stop();
        _viewModel.OpenPortSettingsRequested -= OnOpenPortSettingsRequested;
        _viewModel.OpenFilterSettingsRequested -= OnOpenFilterSettingsRequested;
        _viewModel.TerminalLinesAppended -= OnTerminalLinesAppended;
        _viewModel.PortStateChangedReceived -= OnPortStateChangedReceived;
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
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && TerminalListBox.SelectedItems.Count > 0)
        {
            var lines = TerminalListBox.SelectedItems
                .OfType<TerminalLineViewModel>()
                .OrderBy(l => l.LineId)
                .Select(l => l.ToPlainTextLine());

            Clipboard.SetText(string.Join(Environment.NewLine, lines));
            _viewModel.StatusMessage = $"Copied {TerminalListBox.SelectedItems.Count} line(s) to clipboard";
            e.Handled = true;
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
