using System.Globalization;
using System.Text;

namespace SerialWorkBench.Core.Terminal;

/// <summary>
/// Continuous live session logger that backfills existing terminal messages when enabled,
/// streams all subsequent completed lines directly to disk, and automatically rolls over
/// to a new dated file whenever timestamps cross midnight (YYYY-MM-DD).
/// </summary>
public sealed class DailyRollingSessionLogger : IDisposable
{
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private DateOnly? _currentFileDate;
    private string? _logDirectory;
    private string? _currentFilePath;
    private long _lastLoggedLineId;
    private bool _isLogging;
    private bool _disposed;

    public bool IsLogging
    {
        get { lock (_gate) return _isLogging; }
    }

    public string? CurrentFilePath
    {
        get { lock (_gate) return _currentFilePath; }
    }

    public string? LogDirectory
    {
        get { lock (_gate) return _logDirectory; }
    }

    public long LinesWritten
    {
        get { lock (_gate) return _linesWritten; }
    }

    private long _linesWritten;

    public static string GetDefaultLogDirectory()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(docs, "SerialWorkBench", "Logs");
    }

    public static string BuildFilePathForDate(string directory, DateOnly date)
        => Path.Combine(directory, $"SerialWorkBench_{date:yyyy-MM-dd}.log");

    /// <summary>
    /// Starts continuous logging into <paramref name="directory"/>, immediately writing any
    /// already-buffered completed lines so nothing currently visible in the terminal is missed.
    /// </summary>
    public string Start(string directory, IEnumerable<TerminalLineSnapshot> existingLines, DateTimeOffset? startTimestamp = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(existingLines);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            StopLocked();

            Directory.CreateDirectory(directory);
            _logDirectory = directory;
            _isLogging = true;
            _linesWritten = 0;
            _lastLoggedLineId = 0;

            var anyWritten = false;
            foreach (var line in existingLines)
            {
                if (!line.IsComplete)
                {
                    continue;
                }

                WriteLineLocked(line);
                anyWritten = true;
            }

            // Ensure today's log file is created immediately even if the terminal is currently empty
            if (!anyWritten)
            {
                var initialDate = DateOnly.FromDateTime((startTimestamp ?? DateTimeOffset.Now).LocalDateTime);
                EnsureWriterForDateLocked(initialDate);
            }

            _writer?.Flush();
            return _currentFilePath!;
        }
    }

    /// <summary>
    /// Writes a completed terminal line to the active daily log file, rolling over automatically at midnight.
    /// </summary>
    public void WriteLine(TerminalLineSnapshot line)
    {
        ArgumentNullException.ThrowIfNull(line);

        lock (_gate)
        {
            if (!_isLogging || _disposed)
            {
                return;
            }

            if (line.LineId <= _lastLoggedLineId)
            {
                return;
            }

            WriteLineLocked(line);
            _writer?.Flush();
        }
    }

    /// <summary>
    /// Stops logging, optionally flushing any currently open (partial) lines before closing the file.
    /// </summary>
    public void Stop(IEnumerable<TerminalLineSnapshot>? openLinesToFlush = null)
    {
        lock (_gate)
        {
            if (!_isLogging)
            {
                return;
            }

            if (openLinesToFlush is not null)
            {
                foreach (var open in openLinesToFlush)
                {
                    if (!open.IsComplete && !string.IsNullOrEmpty(open.Text) && open.LineId > _lastLoggedLineId)
                    {
                        WriteLineLocked(open);
                    }
                }
            }

            StopLocked();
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
            StopLocked();
        }
    }

    private void WriteLineLocked(TerminalLineSnapshot line)
    {
        var localTime = line.StartTimestamp.LocalDateTime;
        var lineDate = DateOnly.FromDateTime(localTime);
        EnsureWriterForDateLocked(lineDate);

        var formatted = string.Create(
            CultureInfo.InvariantCulture,
            $"{localTime:yyyy-MM-dd HH:mm:ss.fff}  [{line.PortLabel}] {line.Text}");

        _writer!.WriteLine(formatted);
        _lastLoggedLineId = Math.Max(_lastLoggedLineId, line.LineId);
        _linesWritten++;
    }

    private void EnsureWriterForDateLocked(DateOnly date)
    {
        if (_writer is not null && _currentFileDate == date)
        {
            return;
        }

        _writer?.Flush();
        _writer?.Dispose();

        var path = BuildFilePathForDate(_logDirectory!, date);
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        _currentFileDate = date;
        _currentFilePath = path;
    }

    private void StopLocked()
    {
        _isLogging = false;
        try { _writer?.Flush(); } catch { }
        try { _writer?.Dispose(); } catch { }
        _writer = null;
        _currentFileDate = null;
    }
}
