using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Archivers;
using GreedyBackup.Core.Data;
using GreedyBackup.Core.Increments;
using GreedyBackup.Core.Storage;

namespace GreedyBackup.Core.Restore;

public sealed class RestoreOutcome
{
    public int TotalFiles { get; init; }
    public int RestoredFiles { get; init; }
    public int SkippedFiles { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Restores a backup point to a target directory (or to the original location).
///
/// A point is reconstructed by walking the chain Full -> Incremental ... -> point:
/// the manifest state gives the set of files at that moment, and every file is taken from
/// the newest archive in the chain that contains it (Added / Modified / Renamed).
/// Files deleted later in the chain are simply absent from the final state and are not restored.
/// </summary>
public sealed class RestoreEngine
{
    private readonly Database _db;
    private readonly JobRepository _jobs;
    private readonly BackupPointRepository _points;
    private readonly StorageProviderFactory _storageFactory;
    private readonly IArchiver _archiver;
    private readonly string _sevenZipPath;
    private readonly string? _fixedWorkDirectory;

    public RestoreEngine(
        Database db,
        StorageProviderFactory storageFactory,
        IArchiver archiver,
        string sevenZipPath,
        string? workDirectory = null)
    {
        _db = db;
        _jobs = new JobRepository(db);
        _points = new BackupPointRepository(db);
        _storageFactory = storageFactory;
        _archiver = archiver;
        _sevenZipPath = sevenZipPath;
        _fixedWorkDirectory = workDirectory;
    }

    public async Task<RestoreOutcome> RestoreAsync(
        RestoreRequestDto request,
        Action<RestoreProgressDto>? onProgress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.JobId))
        {
            throw new InvalidOperationException("Job id is required.");
        }
        if (string.IsNullOrWhiteSpace(request.BackupPointId))
        {
            throw new InvalidOperationException("Backup point id is required.");
        }
        if (!request.RestoreToOriginalLocation && string.IsNullOrWhiteSpace(request.TargetDirectory))
        {
            throw new InvalidOperationException("Target directory is required.");
        }

        var job = _jobs.Get(request.JobId) ?? throw new InvalidOperationException($"Job '{request.JobId}' was not found.");
        var point = _points.Get(request.BackupPointId) ?? throw new InvalidOperationException($"Backup point '{request.BackupPointId}' was not found.");
        if (!string.Equals(point.JobId, job.Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The backup point does not belong to the selected job.");
        }
        if (point.Status != "Completed")
        {
            throw new InvalidOperationException($"Backup point status is '{point.Status}'; only completed points can be restored.");
        }
        if (job.Targets.Count == 0)
        {
            throw new InvalidOperationException("The job has no storage targets.");
        }

        // 1-2. Chain and manifest state at the selected point.
        var (chain, manifests, state) = ResolveChain(job.Id, point.Id);

        // 3. Files to restore (optionally filtered by exact manifest paths).
        HashSet<string>? filter = request.Files is { Count: > 0 }
            ? new HashSet<string>(request.Files, StringComparer.OrdinalIgnoreCase)
            : null;
        var selected = state.Entries.Values
            .Where(e => e.EntryType == "File" && (filter is null || filter.Contains(e.Path)))
            .OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 4. Source point for every file: the newest point in the chain that archived it.
        var byPoint = new Dictionary<string, Dictionary<string, ManifestEntryDto>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in chain)
        {
            var map = new Dictionary<string, ManifestEntryDto>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in manifests[p.Id])
            {
                if (e.ChangeKind is ChangeKinds.Added or ChangeKinds.Modified or ChangeKinds.Renamed)
                {
                    map[e.Path] = e;
                }
            }
            byPoint[p.Id] = map;
        }

        var warnings = new List<string>();
        var sourceOf = new Dictionary<string, BackupPointDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in selected)
        {
            for (var i = chain.Count - 1; i >= 0; i--)
            {
                if (byPoint[chain[i].Id].ContainsKey(file.Path))
                {
                    sourceOf[file.Path] = chain[i];
                    break;
                }
            }
            if (!sourceOf.ContainsKey(file.Path))
            {
                warnings.Add($"No archive in the chain contains '{file.Path}'.");
            }
        }

        var total = selected.Count;
        var restored = 0;
        var skipped = 0;
        var handled = 0;
        var percent = 0.0;

        void Report(string stage, string? currentFile, double value)
        {
            percent = Math.Clamp(value, 0, 100);
            onProgress?.Invoke(new RestoreProgressDto
            {
                JobId = job.Id,
                Stage = stage,
                CurrentFile = currentFile,
                ProgressPercent = percent,
                TotalFiles = total,
                RestoredFiles = restored,
                SkippedFiles = skipped,
            });
        }

        Report("Preparing", null, 0);

        var workDir = Path.Combine(ResolveWorkDirectory(), "restore_" + Guid.NewGuid().ToString("N"));
        try
        {
            var password = _storageFactory.GetArchivePassword(job.Id);

            foreach (var p in chain)
            {
                ct.ThrowIfCancellationRequested();

                var filesForPoint = selected
                    .Where(f => sourceOf.TryGetValue(f.Path, out var src) && src.Id == p.Id)
                    .ToList();
                if (filesForPoint.Count == 0)
                {
                    continue;
                }

                var parts = p.ArchiveParts.Count > 0
                    ? p.ArchiveParts.ToList()
                    : p.ArchiveKey is null ? new List<string>() : new List<string> { p.ArchiveKey };
                if (parts.Count == 0)
                {
                    warnings.Add($"Backup point {p.Id} has no archive; {filesForPoint.Count} file(s) were not restored.");
                    skipped += filesForPoint.Count;
                    handled += filesForPoint.Count;
                    continue;
                }

                var archivedPaths = byPoint[p.Id].Keys.ToList();
                var usesAbsolutePaths = p.ArchiveLayout == ArchivePathLayout.Absolute;
                var baseDir = usesAbsolutePaths
                    ? null
                    : ArchivePaths.GetCommonBase(archivedPaths)
                      ?? throw new InvalidOperationException("Cannot determine the archive base directory.");

                var pointWork = Path.Combine(workDir, p.Id[..Math.Min(8, p.Id.Length)]);
                var extractDir = Path.Combine(pointWork, "extract");
                Directory.CreateDirectory(extractDir);

                var extracted = false;
                Exception? lastError = null;
                foreach (var target in job.Targets)
                {
                    try
                    {
                        Report("Downloading", null, 5 + 85.0 * handled / Math.Max(1, total));
                        using var storage = _storageFactory.Create(job, target);
                        var archiveLocal = await AcquireArchiveAsync(storage, parts, pointWork, ct).ConfigureAwait(false);

                        Report("Extracting", null, 5 + 85.0 * handled / Math.Max(1, total));
                        var extract = await _archiver.ExtractAsync(archiveLocal, extractDir, password, _sevenZipPath, ct).ConfigureAwait(false);
                        if (!extract.Success)
                        {
                            throw new InvalidOperationException(extract.Error ?? "7-Zip failed to extract the archive.");
                        }
                        if (!string.IsNullOrEmpty(extract.Warning))
                        {
                            warnings.Add(extract.Warning);
                        }

                        extracted = true;
                        break;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                    }
                }

                if (!extracted)
                {
                    throw new InvalidOperationException($"Could not extract the archive of point {p.Id} from any target: {lastError?.Message}");
                }

                foreach (var file in filesForPoint)
                {
                    ct.ThrowIfCancellationRequested();

                    var relative = usesAbsolutePaths
                        ? ArchivePaths.ToExtractedRelativePath(
                            ArchivePaths.MapArchivePath(file.Path, p.ArchiveRoots))
                        : Path.GetRelativePath(baseDir!, file.Path);
                    var extractedPath = Path.Combine(extractDir, relative);
                    if (!File.Exists(extractedPath))
                    {
                        warnings.Add($"File '{file.Path}' is missing from the archive.");
                        skipped++;
                        handled++;
                        Report("Restoring", file.Path, 5 + 90.0 * handled / Math.Max(1, total));
                        continue;
                    }

                    try
                    {
                        var destination = BuildDestination(request, file.Path);
                        if (File.Exists(destination))
                        {
                            if (request.ConflictPolicy == ConflictPolicy.Skip)
                            {
                                skipped++;
                                handled++;
                                Report("Restoring", file.Path, 5 + 90.0 * handled / Math.Max(1, total));
                                continue;
                            }
                            if (request.ConflictPolicy == ConflictPolicy.Rename)
                            {
                                destination = MakeUniquePath(destination);
                            }
                        }

                        var dir = Path.GetDirectoryName(destination);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            Directory.CreateDirectory(dir);
                        }

                        File.Copy(extractedPath, destination, overwrite: true);
                        if (file.LastWriteUtc is { } lastWrite)
                        {
                            try
                            {
                                File.SetLastWriteTimeUtc(destination, lastWrite.UtcDateTime);
                            }
                            catch
                            {
                                // Not critical: the content is restored.
                            }
                        }

                        restored++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        warnings.Add($"Could not restore '{file.Path}': {ex.Message}");
                        skipped++;
                    }

                    handled++;
                    Report("Restoring", file.Path, 5 + 90.0 * handled / Math.Max(1, total));
                }

                TryDeleteDirectory(pointWork);
            }

            Report("Done", null, 100);
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }

        return new RestoreOutcome
        {
            TotalFiles = total,
            RestoredFiles = restored,
            SkippedFiles = skipped,
            Warnings = warnings,
        };
    }

    private string ResolveWorkDirectory()
        => _fixedWorkDirectory ?? ServiceSettings.GetWorkDirectory(_db);

    /// <summary>File state of a backup point as of that moment (manifests applied along the chain).</summary>
    public ManifestState GetState(string jobId, string backupPointId)
        => ResolveChain(jobId, backupPointId).State;

    /// <summary>
    /// Builds the chain that ends at the point: the last full backup at or before it,
    /// then incrementals up to the point, together with all manifests and the resulting state.
    /// </summary>
    private (List<BackupPointDto> Chain, Dictionary<string, IReadOnlyList<ManifestEntryDto>> Manifests, ManifestState State) ResolveChain(
        string jobId,
        string backupPointId)
    {
        var job = _jobs.Get(jobId) ?? throw new InvalidOperationException($"Job '{jobId}' was not found.");
        var point = _points.Get(backupPointId) ?? throw new InvalidOperationException($"Backup point '{backupPointId}' was not found.");
        if (!string.Equals(point.JobId, job.Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The backup point does not belong to the selected job.");
        }
        if (point.Status != "Completed")
        {
            throw new InvalidOperationException($"Backup point status is '{point.Status}'; only completed points can be restored.");
        }

        var completed = _points.GetByJob(job.Id)
            .Where(p => p.Status == "Completed" && p.StartedUtc <= point.StartedUtc)
            .OrderBy(p => p.StartedUtc)
            .ToList();
        var full = completed.LastOrDefault(p => p.Type == BackupType.Full)
                   ?? throw new InvalidOperationException("The backup chain has no full backup.");
        var chain = completed.Where(p => p.StartedUtc >= full.StartedUtc).ToList();
        if (chain.All(p => p.Id != point.Id))
        {
            chain.Add(point);
            chain = chain.OrderBy(p => p.StartedUtc).ToList();
        }

        var manifests = new Dictionary<string, IReadOnlyList<ManifestEntryDto>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in chain)
        {
            manifests[p.Id] = _points.GetManifest(p.Id);
        }

        var state = ManifestState.FromFull(manifests[full.Id]);
        foreach (var p in chain.Where(p => p.Id != full.Id && p.Type == BackupType.Incremental))
        {
            state = state.Apply(manifests[p.Id]);
        }

        return (chain, manifests, state);
    }

    /// <summary>
    /// Maps an original absolute path to a relative path under the target directory:
    /// "C:\Data\a.txt" -> "C\Data\a.txt", "\\server\share\a.txt" -> "UNC\server\share\a.txt".
    /// </summary>
    public static string ToTargetRelativePath(string originalPath)
    {
        if (originalPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return Path.Combine("UNC", originalPath.TrimStart('\\').Replace('/', '\\'));
        }

        var root = Path.GetPathRoot(originalPath);
        if (!string.IsNullOrEmpty(root))
        {
            var withoutRoot = originalPath[root.Length..].TrimStart('\\', '/');
            var rootName = root.TrimEnd('\\', '/').TrimEnd(':');
            if (rootName.Length == 0)
            {
                rootName = "root";
            }
            return string.IsNullOrEmpty(withoutRoot) ? rootName : Path.Combine(rootName, withoutRoot);
        }

        return originalPath.TrimStart('\\', '/');
    }

    private static string BuildDestination(RestoreRequestDto request, string originalPath)
    {
        if (request.RestoreToOriginalLocation)
        {
            return originalPath;
        }
        return Path.Combine(request.TargetDirectory, ToTargetRelativePath(originalPath));
    }

    private static string MakeUniquePath(string path)
    {
        var dir = Path.GetDirectoryName(path) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; i < 10_000; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }
        return Path.Combine(dir, $"{name} ({Guid.NewGuid():N}){ext}");
    }

    private static async Task<string> AcquireArchiveAsync(
        IStorageProvider storage,
        IReadOnlyList<string> parts,
        string pointWork,
        CancellationToken ct)
    {
        if (storage is FileSystemStorageProvider fileSystem)
        {
            // Local folder or SMB share: all volumes already live in the same folder.
            var first = Path.Combine(fileSystem.Root, parts[0].Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(first))
            {
                throw new InvalidOperationException($"Archive not found: {first}");
            }
            return first;
        }

        var downloadDir = Path.Combine(pointWork, "download");
        Directory.CreateDirectory(downloadDir);
        string? firstLocal = null;
        foreach (var part in parts)
        {
            ct.ThrowIfCancellationRequested();
            var local = Path.Combine(downloadDir, Path.GetFileName(part));
            await storage.DownloadAsync(part, local, null, ct).ConfigureAwait(false);
            firstLocal ??= local;
        }
        return firstLocal ?? throw new InvalidOperationException("The archive has no parts.");
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best effort cleanup.
        }
    }
}
