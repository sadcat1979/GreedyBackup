using ILogger = Serilog.ILogger;
using System.Diagnostics;
using System.Globalization;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core;
using GreedyBackup.Core.Archivers;
using GreedyBackup.Core.Chains;
using GreedyBackup.Core.Data;
using GreedyBackup.Core.Files;
using GreedyBackup.Core.Increments;
using GreedyBackup.Core.Planning;
using GreedyBackup.Core.Retention;
using GreedyBackup.Core.Snapshots;
using GreedyBackup.Core.Storage;
using Serilog;

namespace GreedyBackup.Service;

/// <summary>
/// Executes one backup job end to end:
/// snapshot -> scan -> detect changes -> 7-Zip archive -> verify -> upload -> retention -> manifest.
/// </summary>
public sealed class JobRunner
{
    private readonly JobRepository _jobs;
    private readonly Database _db;
    private readonly BackupPointRepository _points;
    private readonly SnapshotManager _snapshots;
    private readonly IArchiver _archiver;
    private readonly StorageProviderFactory _storageFactory;
    private readonly JobStatusRegistry _statuses;
    private readonly FileEnumerator _enumerator = new();
    private readonly MetadataChangeDetector _detector = new();
    private readonly string _sevenZipPath;
    private readonly string? _fixedWorkDirectory;

    public JobRunner(
        Database db,
        SnapshotManager snapshots,
        IArchiver archiver,
        StorageProviderFactory storageFactory,
        JobStatusRegistry statuses,
        string sevenZipPath,
        string? workDirectory = null)
    {
        _db = db;
        _jobs = new JobRepository(db);
        _points = new BackupPointRepository(db);
        _snapshots = snapshots;
        _archiver = archiver;
        _storageFactory = storageFactory;
        _statuses = statuses;
        _sevenZipPath = sevenZipPath;
        _fixedWorkDirectory = workDirectory;
    }

    public async Task<JobRunState> RunAsync(string jobId, CancellationToken ct)
    {
        var job = _jobs.Get(jobId) ?? throw new ServiceException($"Job '{jobId}' was not found.");
        var existingPoints = _points.GetByJob(jobId);
        var plannedType = NextBackupPlanner.Decide(job, existingPoints);
        var parentId = existingPoints
            .Where(p => p.Status == "Completed")
            .OrderByDescending(p => p.StartedUtc)
            .FirstOrDefault()?.Id;

        var pointId = Guid.NewGuid().ToString("N");
        var point = new BackupPointDto
        {
            Id = pointId,
            JobId = jobId,
            Type = plannedType,
            ParentId = plannedType == BackupType.Incremental ? parentId : null,
            StartedUtc = DateTimeOffset.UtcNow,
            Status = "Running",
        };
        _points.Upsert(point);

        _statuses.SetState(jobId, JobRunState.Running);
        var log = Log.ForContext("JobId", jobId);
        var tempFiles = new List<string>();

        try
        {
            log.Information("Job '{Name}' started: {Type} backup, point {PointId}.", job.Name, plannedType, pointId);

            if (job.Sources.Count == 0)
            {
                throw new ServiceException("The job has no sources.");
            }
            if (job.Targets.Count == 0)
            {
                throw new ServiceException("The job has no storage targets.");
            }

            // 1. Snapshot
            _statuses.SetStage(jobId, "Snapshot");
            using var session = _snapshots.Create(jobId, job.VssMode, job.Sources);
            foreach (var warning in session.Warnings)
            {
                log.Warning("{Warning}", warning);
            }
            log.Information("Snapshot: {State} ({Provider}).", session.IsActive ? "active" : "not used", session.ProviderName);

            // 2. Scan
            _statuses.SetStage(jobId, "Scan");
            _statuses.SetProgress(jobId, 2);
            var warnings = new List<string>();
            var files = Scan(job, session, log, warnings, ct);

            // 3. Change detection
            _statuses.SetStage(jobId, "Change detection");
            _statuses.SetProgress(jobId, 5);
            ChangeSet? changeSet = null;
            ManifestState? previousState = null;
            if (plannedType == BackupType.Incremental)
            {
                previousState = BuildState(jobId, existingPoints);
                changeSet = _detector.Detect(previousState, files, job.UseSha256, ct);
                log.Information(
                    "Changes: {Added} added, {Modified} modified, {Deleted} deleted, {Renamed} renamed, {Unchanged} unchanged.",
                    changeSet.Added, changeSet.Modified, changeSet.Deleted, changeSet.Renamed, changeSet.Unchanged);
            }

            // 4. Files to archive
            var toArchive = SelectFilesToArchive(plannedType, files, changeSet);
            var manifestEntries = BuildManifest(plannedType, files, changeSet);
            var archivePassword = _storageFactory.GetArchivePassword(jobId);

            string? firstKey = null;
            var remoteParts = new List<string>();
            string? archiveSha = null;
            long? archiveSize = null;

            if (toArchive.Count == 0)
            {
                log.Information("No changed files; the backup point is recorded without an archive.");
            }
            else
            {
                // 5. Archive
                _statuses.SetStage(jobId, "Archiving");
                var workDirectory = ResolveWorkDirectory();
                Directory.CreateDirectory(workDirectory);
                var outputPath = Path.Combine(workDirectory, $"{jobId}_{pointId}.7z");
                tempFiles.Add(outputPath);

                var progress = new Progress<double>(p => _statuses.SetProgress(jobId, 5 + p * 50));
                var result = await _archiver.CreateAsync(
                    new ArchiveRequest
                    {
                        Files = toArchive.Select(f => f.ReadFrom).ToList(),
                        OutputArchivePath = outputPath,
                        CompressionLevel = job.CompressionLevel,
                        Threads = job.Threads,
                        DictionarySizeMb = job.DictionarySizeMb,
                        VolumeSizeMb = job.VolumeSizeMb,
                        Password = archivePassword,
                        EncryptFileNames = job.EncryptFileNames,
                        SevenZipPath = _sevenZipPath,
                    },
                    progress,
                    ct).ConfigureAwait(false);

                if (!result.Success)
                {
                    throw new ServiceException(result.Error ?? "7-Zip failed to create the archive.");
                }
                if (!string.IsNullOrEmpty(result.Warning))
                {
                    warnings.Add(result.Warning);
                    log.Warning("{Warning}", result.Warning);
                }
                tempFiles.AddRange(result.Parts);
                archiveSha = result.Sha256;
                archiveSize = result.TotalSize;
                point.ArchiveLayout = result.PathLayout;
                point.ArchiveRoots = result.PathLayout == ArchivePathLayout.Absolute
                    ? BuildArchiveRoots(toArchive)
                    : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                // 6. Verify
                if (job.VerifyAfterBackup)
                {
                    _statuses.SetStage(jobId, "Verifying");
                    _statuses.SetProgress(jobId, 58);
                    var verify = await _archiver.TestAsync(result.ArchivePath!, archivePassword, _sevenZipPath, ct).ConfigureAwait(false);
                    if (!verify.Success)
                    {
                        throw new ServiceException($"Archive verification failed: {verify.Message}");
                    }
                }

                // 7. Upload to every target
                _statuses.SetStage(jobId, "Uploading");
                var archiveKeys = BuildArchiveKeys(
                    job.Name, point.StartedUtc, result.Parts.Count, _points.GetArchiveKeys());
                var uploadedTargets = 0;

                foreach (var target in job.Targets)
                {
                    try
                    {
                        using var storage = _storageFactory.Create(job, target);
                        var targetKeys = new List<string>();
                        for (var partIndex = 0; partIndex < result.Parts.Count; partIndex++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var part = result.Parts[partIndex];
                            var key = archiveKeys[partIndex];
                            var uploadProgress = new Progress<double>(p => _statuses.SetProgress(jobId, 60 + p * 35));
                            await storage.UploadAsync(part, key, uploadProgress, ct).ConfigureAwait(false);
                            targetKeys.Add(key);
                        }

                        if (remoteParts.Count == 0)
                        {
                            remoteParts = targetKeys;
                            firstKey = targetKeys.FirstOrDefault();
                        }
                        uploadedTargets++;
                        log.Information("Uploaded {Count} part(s) to target '{Target}'.", targetKeys.Count, target.Name);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Target '{target.Name}' failed: {ex.Message}");
                        log.Error(ex, "Upload to target '{Target}' failed.", target.Name);
                    }
                }

                if (uploadedTargets == 0)
                {
                    throw new ServiceException("No storage target accepted the archive: " + string.Join("; ", warnings));
                }
            }

            // 8. Save manifest and complete the point
            _statuses.SetStage(jobId, "Finalizing");
            _points.ReplaceManifest(pointId, manifestEntries);
            point.Status = "Completed";
            point.CompletedUtc = DateTimeOffset.UtcNow;
            point.ArchiveKey = firstKey;
            point.ArchiveParts = remoteParts;
            point.ArchiveSha256 = archiveSha;
            point.ArchiveSize = archiveSize;
            point.FileCount = toArchive.Count;
            point.Error = warnings.Count > 0 ? string.Join("; ", warnings) : null;
            _points.Upsert(point);

            // 9. Retention
            ApplyRetention(job, log);

            _statuses.SetProgress(jobId, 100);
            _statuses.SetStage(jobId, "Done");
            _statuses.SetState(jobId, warnings.Count > 0 ? JobRunState.Warning : JobRunState.Completed);
            _statuses.SetError(jobId, warnings.Count > 0 ? string.Join("; ", warnings) : null);
            log.Information("Job '{Name}' completed: {Files} file(s), {Size} bytes.", job.Name, toArchive.Count, archiveSize ?? 0);
            return warnings.Count > 0 ? JobRunState.Warning : JobRunState.Completed;
        }
        catch (OperationCanceledException)
        {
            point.Status = "Cancelled";
            point.CompletedUtc = DateTimeOffset.UtcNow;
            point.Error = "Cancelled by user.";
            _points.Upsert(point);
            _statuses.SetState(jobId, JobRunState.Cancelled);
            _statuses.SetError(jobId, "Cancelled by user.");
            log.Warning("Job '{Name}' was cancelled.", job.Name);
            return JobRunState.Cancelled;
        }
        catch (Exception ex)
        {
            point.Status = "Failed";
            point.CompletedUtc = DateTimeOffset.UtcNow;
            point.Error = ex.Message;
            _points.Upsert(point);
            _statuses.SetState(jobId, JobRunState.Failed);
            _statuses.SetError(jobId, ex.Message);
            log.Error(ex, "Job '{Name}' failed.", job.Name);
            return JobRunState.Failed;
        }
        finally
        {
            CleanupTemp(tempFiles, log);
        }
    }

    private string ResolveWorkDirectory()
        => _fixedWorkDirectory ?? ServiceSettings.GetWorkDirectory(_db);

    private List<FileEntry> Scan(JobDto job, SnapshotSession session, ILogger log, List<string> warnings, CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<FileEntry>();

        foreach (var source in job.Sources)
        {
            ct.ThrowIfCancellationRequested();
            // 7-Zip and the file APIs must read through the mounted snapshot drive letter;
            // the raw \\?\GLOBALROOT device path is not usable by the archiver.
            var mappedSource = session.MapPathForArchiver(source);
            var isFile = File.Exists(PathUtil.ToExtended(mappedSource));
            var entries = _enumerator.Enumerate(
                mappedSource,
                job.IncludeMasks,
                job.ExcludeMasks,
                warning =>
                {
                    log.Warning("{Warning}", warning);
                    warnings.Add(warning);
                },
                ct);

            foreach (var entry in entries)
            {
                var original = isFile ? source : Path.Combine(source, entry.RelativePath);
                if (!seen.Add(original))
                {
                    continue;
                }

                result.Add(new FileEntry
                {
                    FullPath = original,
                    RelativePath = entry.RelativePath,
                    Size = entry.Size,
                    LastWriteUtc = entry.LastWriteUtc,
                    ReadPath = entry.FullPath,
                });
            }
        }

        return result;
    }

    /// <summary>
    /// Maps original volume roots to the roots actually used for reading an archive. This is
    /// only needed for absolute (multi-drive) archives: VSS mounts replace the drive letter
    /// (C:\ -> Z:\), while manifests keep the original paths.
    /// </summary>
    private static Dictionary<string, string> BuildArchiveRoots(IEnumerable<FileEntry> files)
    {
        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var originalRoot = Path.GetPathRoot(file.FullPath);
            var readRoot = Path.GetPathRoot(file.ReadFrom);
            if (string.IsNullOrEmpty(originalRoot)
                || string.IsNullOrEmpty(readRoot)
                || string.Equals(originalRoot, readRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            roots[originalRoot] = readRoot;
        }
        return roots;
    }

    private ManifestState BuildState(string jobId, IReadOnlyList<BackupPointDto> points)
    {
        var completed = points
            .Where(p => p.Status == "Completed")
            .OrderBy(p => p.StartedUtc)
            .ToList();
        var lastFull = completed.LastOrDefault(p => p.Type == BackupType.Full);
        if (lastFull is null)
        {
            return ManifestState.Empty;
        }

        var state = ManifestState.FromFull(_points.GetManifest(lastFull.Id));
        foreach (var incremental in completed.Where(p => p.Type == BackupType.Incremental && p.StartedUtc > lastFull.StartedUtc))
        {
            state = state.Apply(_points.GetManifest(incremental.Id));
        }
        return state;
    }

    private static List<FileEntry> SelectFilesToArchive(BackupType type, List<FileEntry> files, ChangeSet? changeSet)
    {
        if (type == BackupType.Full || changeSet is null)
        {
            return files;
        }

        var changedPaths = changeSet.Changes
            .Where(c => c.ChangeKind is ChangeKinds.Added or ChangeKinds.Modified or ChangeKinds.Renamed)
            .Select(c => c.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return files.Where(f => changedPaths.Contains(f.FullPath)).ToList();
    }

    private static List<ManifestEntryDto> BuildManifest(BackupType type, List<FileEntry> files, ChangeSet? changeSet)
    {
        if (type == BackupType.Full || changeSet is null)
        {
            return files.Select(f => new ManifestEntryDto
            {
                Path = f.FullPath,
                EntryType = "File",
                Size = f.Size,
                LastWriteUtc = f.LastWriteUtc,
                ChangeKind = ChangeKinds.Added,
            }).ToList();
        }

        return changeSet.Changes.ToList();
    }

    private void ApplyRetention(JobDto job, ILogger log)
    {
        if (job.KeepChains <= 0 && job.KeepDays <= 0)
        {
            return;
        }

        var points = _points.GetByJob(job.Id);
        var decision = RetentionEngine.Evaluate(
            points,
            new RetentionPolicy
            {
                KeepChains = job.KeepChains,
                KeepDays = job.KeepDays,
                CombineMode = job.RetentionCombineMode,
            },
            DateTimeOffset.UtcNow);

        foreach (var point in decision.PointsToDelete)
        {
            try
            {
                foreach (var target in job.Targets)
                {
                    try
                    {
                        using var storage = _storageFactory.Create(job, target);
                        foreach (var key in point.ArchiveParts.Concat(new[] { point.ArchiveKey }))
                        {
                            if (!string.IsNullOrEmpty(key))
                            {
                                storage.DeleteAsync(key, CancellationToken.None).GetAwaiter().GetResult();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        log.Warning(ex, "Could not delete archives from target '{Target}'.", target.Name);
                    }
                }

                _points.Delete(point.Id);
                log.Information("Retention removed backup point {PointId} ({Type}).", point.Id, point.Type);
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Retention could not remove point {PointId}.", point.Id);
            }
        }
    }

    private static void CleanupTemp(List<string> tempFiles, ILogger log)
    {
        foreach (var path in tempFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Could not delete temporary file {Path}.", path);
            }
        }
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '_' : c).ToArray());
        cleaned = cleaned.Trim('_', '.');
        return string.IsNullOrEmpty(cleaned) ? "job" : cleaned;
    }

    /// <summary>
    /// Archive file name without internal ids or nested folders:
    /// "JobName_20261228-093135.7z" (and .001, .002, ... when the archive is split into volumes).
    /// The timestamp is local time, matching the date/time the user sees.
    /// </summary>
    public static string BuildArchiveKey(
        string jobName, DateTimeOffset startedUtc, int partIndex, int partCount, int disambiguator = 1)
    {
        var stamp = startedUtc.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var suffix = disambiguator > 1 ? $"-{disambiguator}" : string.Empty;
        var name = $"{SafeName(jobName)}_{stamp}{suffix}.7z";
        return partCount > 1 ? $"{name}.{partIndex + 1:000}" : name;
    }

    private static List<string> BuildArchiveKeys(
        string jobName, DateTimeOffset startedUtc, int partCount, IReadOnlySet<string> usedKeys)
    {
        for (var disambiguator = 1; ; disambiguator++)
        {
            var keys = Enumerable.Range(0, partCount)
                .Select(index => BuildArchiveKey(jobName, startedUtc, index, partCount, disambiguator))
                .ToList();
            if (!keys.Any(usedKeys.Contains))
            {
                return keys;
            }
        }
    }
}
