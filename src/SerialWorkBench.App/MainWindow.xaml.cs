using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using SerialWorkBench.App.ViewModels;
using SerialWorkBench.App.Views;
using SerialWorkBench.Core.Persistence;
using SerialWorkBench.Hardware.Discovery;
using Wpf.Ui.Controls;

namespace SerialWorkBench.App;

public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _viewModel;
    private readonly WindowsDeviceChangeMonitor _deviceMonitor;
    private HwndSource? _hwndSource;
    private FilterSettingsWindow? _filterWindow;

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainViewModel(
            new WindowsSerialPortEnumerator(),
            new JsonDeviceProfileStore(),
            new JsonFilterConfigStore());
        _viewModel.OpenPortSettingsRequested += OnOpenPortSettingsRequested;
        _viewModel.OpenFilterSettingsRequested += OnOpenFilterSettingsRequested;

        DataContext = _viewModel;

        _deviceMonitor = new WindowsDeviceChangeMonitor();
        _deviceMonitor.DevicesChanged += OnDevicesChanged;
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
        _viewModel.OpenPortSettingsRequested -= OnOpenPortSettingsRequested;
        _viewModel.OpenFilterSettingsRequested -= OnOpenFilterSettingsRequested;
        _deviceMonitor.DevicesChanged -= OnDevicesChanged;
        _hwndSource?.RemoveHook(WndProc);
        _deviceMonitor.Dispose();
        _filterWindow?.Close();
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

    private void OnOpenPortSettingsRequested(PortItemViewModel port)
    {
        var settingsVm = new PortSettingsViewModel(port);
        var dialog = new PortSettingsWindow(settingsVm)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            port.ApplySettings(settingsVm.BuildSettings());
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
}
