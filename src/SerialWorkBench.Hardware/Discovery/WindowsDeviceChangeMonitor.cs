using System.Runtime.InteropServices;

namespace SerialWorkBench.Hardware.Discovery;

/// <summary>
/// Registers for Win32 COM-port device interface notifications on a host window handle and
/// emits a debounced <see cref="DevicesChanged"/> event whenever USB/serial devices are plugged or unplugged.
/// </summary>
public sealed class WindowsDeviceChangeMonitor : IDisposable
{
    public const int WmDeviceChange = 0x0219;

    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int DbtDevNodesChanged = 0x0007;
    private const uint DbtDevTypDeviceInterface = 0x00000005;
    private const uint DeviceNotifyWindowHandle = 0x00000000;

    private static readonly Guid GuidDevInterfaceComPort = new("86E0D1E0-8089-11D0-9CE4-08003E301F73");

    private readonly TimeSpan _debounceInterval;
    private readonly object _timerGate = new();
    private Timer? _debounceTimer;
    private IntPtr _notificationHandle = IntPtr.Zero;
    private bool _disposed;

    public event EventHandler? DevicesChanged;

    public WindowsDeviceChangeMonitor(TimeSpan? debounceInterval = null)
    {
        _debounceInterval = debounceInterval ?? TimeSpan.FromMilliseconds(250);
    }

    /// <summary>
    /// Registers COM-port interface PnP notifications against the provided top-level HWND.
    /// </summary>
    public bool Register(IntPtr windowHandle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (windowHandle == IntPtr.Zero)
        {
            return false;
        }

        UnregisterNotification();

        var filter = new DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = DbtDevTypDeviceInterface,
            dbcc_reserved = 0,
            dbcc_classguid = GuidDevInterfaceComPort
        };

        _notificationHandle = RegisterDeviceNotificationW(windowHandle, ref filter, DeviceNotifyWindowHandle);
        return _notificationHandle != IntPtr.Zero;
    }

    /// <summary>
    /// Forward incoming window messages from a WPF HwndSource hook to this method.
    /// </summary>
    public void ProcessWindowMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (_disposed || msg != WmDeviceChange)
        {
            return;
        }

        var eventType = wParam.ToInt32();
        if (eventType is DbtDeviceArrival or DbtDeviceRemoveComplete or DbtDevNodesChanged)
        {
            ScheduleDebouncedNotification();
        }
    }

    private void ScheduleDebouncedNotification()
    {
        lock (_timerGate)
        {
            if (_disposed)
            {
                return;
            }

            if (_debounceTimer is null)
            {
                _debounceTimer = new Timer(_ => OnDebounceElapsed(), null, _debounceInterval, Timeout.InfiniteTimeSpan);
            }
            else
            {
                _debounceTimer.Change(_debounceInterval, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void OnDebounceElapsed()
    {
        if (!_disposed)
        {
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void UnregisterNotification()
    {
        if (_notificationHandle != IntPtr.Zero)
        {
            UnregisterDeviceNotification(_notificationHandle);
            _notificationHandle = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        lock (_timerGate)
        {
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }

        UnregisterNotification();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public int dbcc_size;
        public uint dbcc_devicetype;
        public uint dbcc_reserved;
        public Guid dbcc_classguid;
        public short dbcc_name;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterDeviceNotificationW(
        IntPtr hRecipient,
        ref DEV_BROADCAST_DEVICEINTERFACE NotificationFilter,
        uint Flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterDeviceNotification(IntPtr Handle);
}
