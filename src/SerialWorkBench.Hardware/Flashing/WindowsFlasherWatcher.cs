using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SerialWorkBench.Core.Flashing;

namespace SerialWorkBench.Hardware.Flashing;

/// <summary>
/// Ultra-lightweight Win32 process watcher that detects firmware flashers (PlatformIO, esptool,
/// avrdude serial, STM32 UART, Arduino CLI, ESP-IDF, bossac) and automatically requests a
/// temporary COM port release lease from <see cref="PortLeaseCoordinator"/> until the flasher exits.
/// Uses native CreateToolhelp32Snapshot + one-time PEB command-line caching + WaitForExitAsync
/// (0.00% CPU when idle or when no COM ports are connected, zero Admin rights, zero WMI).
/// </summary>
public sealed class WindowsFlasherWatcher : IDisposable
{
    public const string LeaseIdPrefix = "watcher:";

    private const uint Th32csSnapProcess = 0x00000002;
    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ProcessBasicInformationClass = 0;
    private const int MaxCommandLineBytes = 32_768;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    private readonly PortLeaseCoordinator _leaseCoordinator;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _postExitSettleDelay;
    private readonly object _gate = new();
    private readonly HashSet<uint> _inspectedPids = [];
    private readonly HashSet<uint> _activeWatchedPids = [];
    private readonly uint _currentPid = (uint)Environment.ProcessId;

    private Timer? _pollTimer;
    private bool _isActive;
    private int _scanInProgress;
    private bool _disposed;

    public bool IsActive
    {
        get { lock (_gate) return _isActive; }
    }

    public WindowsFlasherWatcher(
        PortLeaseCoordinator leaseCoordinator,
        TimeSpan? pollInterval = null,
        TimeSpan? postExitSettleDelay = null)
    {
        _leaseCoordinator = leaseCoordinator ?? throw new ArgumentNullException(nameof(leaseCoordinator));
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(180);
        _postExitSettleDelay = postExitSettleDelay ?? TimeSpan.FromMilliseconds(180);
    }

    /// <summary>
    /// Enables or pauses the process scan timer. When set to false (e.g. no COM ports are connected
    /// or AutoReleaseOnFlash is turned off), the watcher stops ticking completely (0.00% CPU).
    /// </summary>
    public void SetActive(bool active)
    {
        lock (_gate)
        {
            if (_disposed || _isActive == active)
            {
                return;
            }

            _isActive = active;

            if (active)
            {
                // Pre-seed currently running processes? No: scan immediately so an already-starting flasher is caught.
                _pollTimer ??= new Timer(_ => PollTick(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _pollTimer.Change(TimeSpan.Zero, _pollInterval);
            }
            else
            {
                _pollTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _inspectedPids.Clear();
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isActive = false;
            _pollTimer?.Dispose();
            _pollTimer = null;
            _inspectedPids.Clear();
            _activeWatchedPids.Clear();
        }

        _leaseCoordinator.ReleaseAllByPrefix(LeaseIdPrefix);
    }

    private void PollTick()
    {
        if (_disposed || !IsActive)
        {
            return;
        }

        if (Interlocked.Exchange(ref _scanInProgress, 1) != 0)
        {
            return;
        }

        try
        {
            ScanRunningProcesses();
        }
        catch
        {
            // Never allow transient OS snapshot errors to escape background timer
        }
        finally
        {
            Interlocked.Exchange(ref _scanInProgress, 0);
        }
    }

    private void ScanRunningProcesses()
    {
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == InvalidHandleValue)
        {
            return;
        }

        var currentPids = new HashSet<uint>();
        List<(uint Pid, string ExeName)>? newCandidates = null;

        try
        {
            var entry = new PROCESSENTRY32W
            {
                dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>()
            };

            if (Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    var pid = entry.th32ProcessID;
                    if (pid == 0 || pid == _currentPid)
                    {
                        continue;
                    }

                    currentPids.Add(pid);

                    var exeName = entry.szExeFile;
                    if (!FlasherCommandParser.IsCandidateExecutable(exeName))
                    {
                        continue;
                    }

                    bool alreadyInspected;
                    lock (_gate)
                    {
                        alreadyInspected = _inspectedPids.Contains(pid) || _activeWatchedPids.Contains(pid);
                        if (!alreadyInspected)
                        {
                            _inspectedPids.Add(pid);
                        }
                    }

                    if (!alreadyInspected)
                    {
                        newCandidates ??= [];
                        newCandidates.Add((pid, exeName));
                    }
                }
                while (Process32NextW(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        // Prune exited PIDs so recycled Windows PIDs are inspected fresh
        lock (_gate)
        {
            _inspectedPids.IntersectWith(currentPids);
        }

        if (newCandidates is null)
        {
            return;
        }

        foreach (var (pid, exeName) in newCandidates)
        {
            if (_disposed || !IsActive)
            {
                break;
            }

            var cmdLine = TryReadProcessCommandLine(pid);
            if (string.IsNullOrWhiteSpace(cmdLine))
            {
                continue;
            }

            var match = FlasherCommandParser.TryParse(exeName, cmdLine);
            if (match is null)
            {
                continue;
            }

            TrackFlasherProcess(pid, match);
        }
    }

    private void TrackFlasherProcess(uint pid, FlasherMatch match)
    {
        lock (_gate)
        {
            if (_disposed || !_activeWatchedPids.Add(pid))
            {
                return;
            }
        }

        var leaseId = $"{LeaseIdPrefix}{pid}";
        _leaseCoordinator.AcquireLease(leaseId, match.TargetPortName, match.ToolName);

        _ = Task.Run(() => WaitForExitAndReleaseAsync(pid, leaseId));
    }

    private async Task WaitForExitAndReleaseAsync(uint pid, string leaseId)
    {
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            await proc.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // Process already exited
        }
        catch (InvalidOperationException)
        {
            // Process exited before handle wait
        }
        catch
        {
            // Best-effort wait
        }

        try
        {
            if (!_disposed && _postExitSettleDelay > TimeSpan.Zero)
            {
                await Task.Delay(_postExitSettleDelay).ConfigureAwait(false);
            }
        }
        catch
        {
            // Ignore delay cancellation
        }
        finally
        {
            lock (_gate)
            {
                _activeWatchedPids.Remove(pid);
            }

            _leaseCoordinator.ReleaseLease(leaseId);
        }
    }

    /// <summary>
    /// Reads another same-user process's command line directly from its PEB (no WMI, no Admin).
    /// </summary>
    private static string? TryReadProcessCommandLine(uint pid)
    {
        var hProcess = OpenProcess(ProcessQueryLimitedInformation | ProcessVmRead, false, pid);
        if (hProcess == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var pbi = new PROCESS_BASIC_INFORMATION();
            var status = NtQueryInformationProcess(
                hProcess,
                ProcessBasicInformationClass,
                ref pbi,
                Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(),
                out _);

            if (status != 0 || pbi.PebBaseAddress == IntPtr.Zero)
            {
                return null;
            }

            // Offsets in native PEB & RTL_USER_PROCESS_PARAMETERS
            var is64Bit = IntPtr.Size == 8;
            var processParamsOffset = is64Bit ? 0x20 : 0x10;
            var commandLineOffset = is64Bit ? 0x70 : 0x40;

            if (!ReadIntPtr(hProcess, IntPtr.Add(pbi.PebBaseAddress, processParamsOffset), out var processParamsPtr) ||
                processParamsPtr == IntPtr.Zero)
            {
                return null;
            }

            var unicodeStringSize = Marshal.SizeOf<UNICODE_STRING>();
            var ustrBytes = new byte[unicodeStringSize];
            if (!ReadProcessMemory(hProcess, IntPtr.Add(processParamsPtr, commandLineOffset), ustrBytes, ustrBytes.Length, out var read) ||
                read.ToInt64() < unicodeStringSize)
            {
                return null;
            }

            var handle = GCHandle.Alloc(ustrBytes, GCHandleType.Pinned);
            UNICODE_STRING cmdUnicode;
            try
            {
                cmdUnicode = Marshal.PtrToStructure<UNICODE_STRING>(handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }

            if (cmdUnicode.Length == 0 || cmdUnicode.Length > MaxCommandLineBytes || cmdUnicode.Buffer == IntPtr.Zero)
            {
                return null;
            }

            var cmdBytes = new byte[cmdUnicode.Length];
            if (!ReadProcessMemory(hProcess, cmdUnicode.Buffer, cmdBytes, cmdBytes.Length, out var cmdRead) ||
                cmdRead.ToInt64() <= 0)
            {
                return null;
            }

            var validLen = (int)Math.Min(cmdBytes.Length, cmdRead.ToInt64());
            return Encoding.Unicode.GetString(cmdBytes, 0, validLen).TrimEnd('\0');
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(hProcess);
        }
    }

    private static bool ReadIntPtr(IntPtr hProcess, IntPtr address, out IntPtr value)
    {
        value = IntPtr.Zero;
        var buf = new byte[IntPtr.Size];
        if (!ReadProcessMemory(hProcess, address, buf, buf.Length, out var read) || read.ToInt64() != buf.Length)
        {
            return false;
        }

        value = IntPtr.Size == 8
            ? new IntPtr(BitConverter.ToInt64(buf, 0))
            : new IntPtr(BitConverter.ToInt32(buf, 0));
        return true;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_BASIC_INFORMATION
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2_0;
        public IntPtr Reserved2_1;
        public IntPtr UniqueProcessId;
        public IntPtr Reserved3;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(
        IntPtr hProcess,
        IntPtr lpBaseAddress,
        [Out] byte[] lpBuffer,
        int dwSize,
        out IntPtr lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        ref PROCESS_BASIC_INFORMATION processInformation,
        int processInformationLength,
        out int returnLength);
}
