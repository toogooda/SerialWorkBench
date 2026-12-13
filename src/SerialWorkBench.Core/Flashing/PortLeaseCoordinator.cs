namespace SerialWorkBench.Core.Flashing;

public sealed record PortLease(
    string LeaseId,
    string? TargetPortName,
    string SourceName,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? ExpiresUtc)
{
    public bool TargetsAllPorts => string.IsNullOrWhiteSpace(TargetPortName);

    public bool CoversPort(string portName) =>
        TargetsAllPorts ||
        string.Equals(TargetPortName, portName, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Thread-safe reference-counted coordinator tracking temporary COM port release leases
/// requested by either the Win32 Flasher Watcher or external Named Pipe hooks (e.g. PlatformIO).
/// </summary>
public sealed class PortLeaseCoordinator
{
    public static readonly TimeSpan DefaultExternalLeaseTtl = TimeSpan.FromMinutes(3);

    private readonly object _gate = new();
    private readonly Dictionary<string, PortLease> _leases = new(StringComparer.OrdinalIgnoreCase);

    public event EventHandler? LeasesChanged;

    public int ActiveLeaseCount
    {
        get { lock (_gate) return _leases.Count; }
    }

    public bool AcquireLease(
        string leaseId,
        string? targetPortName,
        string sourceName,
        TimeSpan? ttl = null,
        DateTimeOffset? nowUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);

        var normalizedPort = NormalizePort(targetPortName);
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var expires = ttl.HasValue ? now + ttl.Value : (DateTimeOffset?)null;

        var lease = new PortLease(leaseId, normalizedPort, sourceName.Trim(), now, expires);

        lock (_gate)
        {
            _leases[leaseId] = lease;
        }

        LeasesChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool ReleaseLease(string leaseId)
    {
        if (string.IsNullOrWhiteSpace(leaseId))
        {
            return false;
        }

        bool removed;
        lock (_gate)
        {
            removed = _leases.Remove(leaseId);
        }

        if (removed)
        {
            LeasesChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    /// <summary>
    /// Releases all leases matching a specific COM port (or all global leases if targetPortName is null/"ALL")
    /// for a given lease prefix (e.g. "pipe:").
    /// </summary>
    public int ReleaseByPrefixAndTarget(string leaseIdPrefix, string? targetPortName)
    {
        var normalizedPort = NormalizePort(targetPortName);
        var removedCount = 0;

        lock (_gate)
        {
            var keysToRemove = _leases.Values
                .Where(l =>
                    l.LeaseId.StartsWith(leaseIdPrefix, StringComparison.OrdinalIgnoreCase) &&
                    (normalizedPort is null || l.CoversPort(normalizedPort)))
                .Select(l => l.LeaseId)
                .ToList();

            foreach (var key in keysToRemove)
            {
                if (_leases.Remove(key))
                {
                    removedCount++;
                }
            }
        }

        if (removedCount > 0)
        {
            LeasesChanged?.Invoke(this, EventArgs.Empty);
        }

        return removedCount;
    }

    public int ReleaseAllByPrefix(string leaseIdPrefix)
    {
        var removedCount = 0;
        lock (_gate)
        {
            var keysToRemove = _leases.Keys
                .Where(k => k.StartsWith(leaseIdPrefix, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var key in keysToRemove)
            {
                if (_leases.Remove(key))
                {
                    removedCount++;
                }
            }
        }

        if (removedCount > 0)
        {
            LeasesChanged?.Invoke(this, EventArgs.Empty);
        }

        return removedCount;
    }

    public int PruneExpired(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var removedCount = 0;

        lock (_gate)
        {
            var expiredKeys = _leases.Values
                .Where(l => l.ExpiresUtc.HasValue && l.ExpiresUtc.Value <= now)
                .Select(l => l.LeaseId)
                .ToList();

            foreach (var key in expiredKeys)
            {
                if (_leases.Remove(key))
                {
                    removedCount++;
                }
            }
        }

        if (removedCount > 0)
        {
            LeasesChanged?.Invoke(this, EventArgs.Empty);
        }

        return removedCount;
    }

    public bool IsPortLeased(string? portName, out string? sourceName)
    {
        sourceName = null;
        if (string.IsNullOrWhiteSpace(portName))
        {
            return false;
        }

        var normalized = NormalizePort(portName);
        if (normalized is null)
        {
            return false;
        }

        lock (_gate)
        {
            // Prefer reporting a targeted lease source over a global one if both exist
            PortLease? globalMatch = null;
            foreach (var lease in _leases.Values)
            {
                if (!lease.TargetsAllPorts && string.Equals(lease.TargetPortName, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    sourceName = lease.SourceName;
                    return true;
                }

                if (lease.TargetsAllPorts)
                {
                    globalMatch ??= lease;
                }
            }

            if (globalMatch is not null)
            {
                sourceName = globalMatch.SourceName;
                return true;
            }

            return false;
        }
    }

    public IReadOnlyList<PortLease> GetActiveLeasesSnapshot()
    {
        lock (_gate)
        {
            return _leases.Values.ToList();
        }
    }

    public static string? NormalizePort(string? portName)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            return null;
        }

        var trimmed = portName.Trim();
        if (trimmed.Equals("*", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (trimmed.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..];
        }

        return trimmed.ToUpperInvariant();
    }
}
