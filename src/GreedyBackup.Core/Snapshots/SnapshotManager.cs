using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Data;

namespace GreedyBackup.Core.Snapshots;

/// <summary>
/// Orchestrates snapshot creation for a backup job according to its VSS mode:
/// Never — read files directly; Auto — try VSS and fall back to direct reads with a warning;
/// Always — fail the job if a snapshot cannot be created.
/// Only local fixed NTFS volumes are snapshotted; UNC sources are read directly.
/// </summary>
public sealed class SnapshotManager
{
    private readonly ISnapshotProvider _primary;
    private readonly ISnapshotProvider? _fallback;
    private readonly SnapshotRepository? _repository;
    private readonly SnapshotRetryOptions _retry;
    private readonly Func<bool> _canCreateSnapshots;
    private readonly Action<string>? _log;

    public SnapshotManager(
        ISnapshotProvider primary,
        ISnapshotProvider? fallback = null,
        SnapshotRepository? repository = null,
        SnapshotRetryOptions? retry = null,
        Func<bool>? canCreateSnapshots = null,
        Action<string>? log = null)
    {
        _primary = primary;
        _fallback = fallback;
        _repository = repository;
        _retry = retry ?? new SnapshotRetryOptions();
        _canCreateSnapshots = canCreateSnapshots ?? SnapshotPrivileges.CanCreateSnapshots;
        _log = log;
    }

    public SnapshotSession Create(string? jobId, VssMode mode, IEnumerable<string> sourcePaths)
    {
        if (mode == VssMode.Never)
        {
            return SnapshotSession.Inactive("VSS disabled by job settings.");
        }

        var warnings = new List<string>();
        var volumes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in sourcePaths)
        {
            if (!SnapshotPathMapper.TryGetVolumeRoot(path, out var root))
            {
                warnings.Add($"VSS is not applied to '{path}': only local NTFS volumes are supported.");
                continue;
            }

            var reason = VolumeInspector.GetUnsupportedReason(root);
            if (reason is not null)
            {
                warnings.Add($"VSS is not applied to '{path}': {reason}.");
                continue;
            }

            volumes.Add(root);
        }

        if (volumes.Count == 0)
        {
            return SnapshotSession.Inactive(warnings);
        }

        if (!_canCreateSnapshots())
        {
            return FailOrFallback(
                mode,
                warnings,
                "The process has neither administrator rights nor SeBackupPrivilege; VSS is unavailable.");
        }

        ISnapshotSet? set = null;
        string providerName = string.Empty;
        string? primaryError = null;

        try
        {
            set = SnapshotRetryPolicy.Execute(
                () => _primary.CreateSnapshotSet(volumes),
                _retry,
                (attempt, delay, ex) => _log?.Invoke(
                    $"VSS attempt {attempt} failed ({ex.Message}); retrying in {delay.TotalSeconds:0.#}s."));
            providerName = _primary.Name;
        }
        catch (Exception ex)
        {
            primaryError = ex.Message;
            _log?.Invoke($"Primary snapshot provider '{_primary.Name}' failed: {ex.Message}");

            if (_fallback is not null)
            {
                try
                {
                    set = SnapshotRetryPolicy.Execute(
                        () => _fallback.CreateSnapshotSet(volumes),
                        _retry,
                        (attempt, delay, e) => _log?.Invoke(
                            $"Fallback VSS attempt {attempt} failed ({e.Message}); retrying in {delay.TotalSeconds:0.#}s."));
                    providerName = _fallback.Name;
                    warnings.Add($"Snapshot created by fallback provider '{_fallback.Name}' (no writer coordination).");
                }
                catch (Exception fallbackEx)
                {
                    _log?.Invoke($"Fallback snapshot provider '{_fallback.Name}' failed: {fallbackEx.Message}");
                    primaryError = $"{primaryError}; fallback: {fallbackEx.Message}";
                }
            }
        }

        if (set is null)
        {
            return FailOrFallback(
                mode,
                warnings,
                $"Snapshot could not be created: {primaryError}");
        }

        if (_repository is not null)
        {
            try
            {
                _repository.Add(new SnapshotRecord
                {
                    SetId = set.SetId,
                    JobId = jobId,
                    Provider = providerName,
                    CreatedUtc = DateTimeOffset.UtcNow,
                    Volumes = new Dictionary<string, string>(set.VolumeSnapshots, StringComparer.OrdinalIgnoreCase),
                });
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Could not persist snapshot record: {ex.Message}");
            }
        }

        return new SnapshotSession(set, providerName, warnings, _repository, _log);
    }

    private SnapshotSession FailOrFallback(VssMode mode, List<string> warnings, string message)
    {
        if (mode == VssMode.Always)
        {
            throw new SnapshotException(message);
        }

        // Auto: fall back to direct reads and record a warning.
        warnings.Add(message);
        _log?.Invoke($"VSS fallback: {message}");
        return SnapshotSession.Inactive(warnings);
    }
}

/// <summary>Snapshot lifetime scope for one job run. Always dispose in a finally block.</summary>
public sealed class SnapshotSession : IDisposable
{
    private readonly ISnapshotSet? _set;
    private readonly SnapshotRepository? _repository;
    private readonly Action<string>? _log;
    private bool _disposed;

    public bool IsActive => _set is not null;
    public string ProviderName { get; }
    public IReadOnlyList<string> Warnings { get; }

    internal SnapshotSession(
        ISnapshotSet set,
        string providerName,
        List<string> warnings,
        SnapshotRepository? repository,
        Action<string>? log)
    {
        _set = set;
        ProviderName = providerName;
        Warnings = warnings;
        _repository = repository;
        _log = log;
    }

    private SnapshotSession(string providerName, IReadOnlyList<string> warnings)
    {
        ProviderName = providerName;
        Warnings = warnings;
    }

    internal static SnapshotSession Inactive(string reason)
        => new(string.Empty, new[] { reason });

    internal static SnapshotSession Inactive(IReadOnlyList<string> warnings)
        => new(string.Empty, warnings);

    /// <summary>Returns the path to read: inside the snapshot when active, otherwise the original path.</summary>
    public string MapPath(string originalPath)
    {
        if (_set is null)
        {
            return originalPath;
        }

        try
        {
            return _set.MapPath(originalPath);
        }
        catch (SnapshotException)
        {
            // Path not covered by the snapshot set (e.g. a different volume): read it directly.
            return originalPath;
        }
    }

    /// <summary>
    /// Returns a path readable by 7-Zip: the shadow copy mounted on a drive letter when active,
    /// otherwise the original path.
    /// </summary>
    public string MapPathForArchiver(string originalPath)
    {
        if (_set is null)
        {
            return originalPath;
        }

        try
        {
            return _set.MapPathForArchiver(originalPath);
        }
        catch (SnapshotException)
        {
            return originalPath;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        if (_set is null)
        {
            return;
        }

        var setId = _set.SetId;
        try
        {
            _set.Dispose();
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Failed to delete snapshot set {setId}: {ex.Message}");
        }

        try
        {
            _repository?.Remove(setId);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Failed to remove snapshot record {setId}: {ex.Message}");
        }
    }
}
