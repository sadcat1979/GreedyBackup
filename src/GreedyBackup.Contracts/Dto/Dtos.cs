namespace GreedyBackup.Contracts.Dto;

public enum BackupType
{
    Full = 0,
    Incremental = 1,
}

public enum VssMode
{
    Auto = 0,
    Always = 1,
    Never = 2,
}

public enum ConflictPolicy
{
    Overwrite = 0,
    Skip = 1,
    Rename = 2,
}

public enum JobRunState
{
    Idle = 0,
    Queued = 1,
    Running = 2,
    Completed = 3,
    Warning = 4,
    Failed = 5,
    Cancelled = 6,
}

public enum StorageKind
{
    LocalFolder = 0,
    Smb = 1,
    WebDav = 2,
    Ftp = 3,
    Ftps = 4,
}

public enum ScheduleKind
{
    Daily = 0,
    Weekly = 1,
    AtStartup = 2,
    OnDriveConnected = 3,
}

/// <summary>How chain-count and age limits are combined in retention.</summary>
public enum RetentionCombineMode
{
    /// <summary>Apply both limits: a chain is deleted when it violates either one.</summary>
    All = 0,

    /// <summary>Apply either limit: a chain is deleted only when it violates both.</summary>
    Any = 1,
}

/// <summary>How paths are stored inside an archive.</summary>
public enum ArchivePathLayout
{
    /// <summary>Paths are relative to the common base directory of the archived files.</summary>
    Relative = 0,

    /// <summary>Absolute paths including the drive letter (7-Zip -spf).</summary>
    Absolute = 1,
}

public sealed class ScheduleDto
{
    public ScheduleKind Kind { get; set; } = ScheduleKind.Daily;
    public TimeOnly Time { get; set; } = new(2, 0);
    /// <summary>Days of week for Weekly schedules (Sunday = 0).</summary>
    public List<DayOfWeek> Days { get; set; } = new();
    /// <summary>Volume root (e.g. "E:\\") for OnDriveConnected schedules.</summary>
    public string? DriveRoot { get; set; }
}

public sealed class StorageTargetDto
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public StorageKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>Local path or UNC/URL depending on Kind.</summary>
    public string Location { get; set; } = string.Empty;
    public string? Domain { get; set; }
    public string? Username { get; set; }
    /// <summary>True when a secret is already stored; the secret itself is never sent to the client.</summary>
    public bool HasPassword { get; set; }
    public bool UsePassiveMode { get; set; } = true;
    public bool AllowSelfSignedCertificate { get; set; }
    public string? CertificateThumbprint { get; set; }
    /// <summary>Optional bandwidth limit in KB/s, 0 = unlimited.</summary>
    public int ThrottleKbps { get; set; }
    public int TimeoutSeconds { get; set; } = 60;
    public int RetryCount { get; set; } = 5;
}

public sealed class JobDto
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public List<string> Sources { get; set; } = new();
    public List<string> IncludeMasks { get; set; } = new();
    public List<string> ExcludeMasks { get; set; } = new();
    public BackupType Type { get; set; } = BackupType.Incremental;
    public VssMode VssMode { get; set; } = VssMode.Auto;
    public ScheduleDto Schedule { get; set; } = new();
    public List<StorageTargetDto> Targets { get; set; } = new();
    public int CompressionLevel { get; set; } = 5;
    public int Threads { get; set; }
    public int DictionarySizeMb { get; set; } = 32;
    /// <summary>Split archive into volumes of this size in MB (7z -v); 0 = single archive.</summary>
    public int VolumeSizeMb { get; set; }
    public bool EncryptFileNames { get; set; }
    public bool HasArchivePassword { get; set; }
    /// <summary>Create a new full backup after N incrementals (0 = disabled).</summary>
    public int FullEveryIncrementals { get; set; }
    /// <summary>Keep at most this many chains (0 = unlimited).</summary>
    public int KeepChains { get; set; }
    /// <summary>Keep chains for at most this many days (0 = unlimited).</summary>
    public int KeepDays { get; set; }
    /// <summary>Whether the chain-count and age limits are combined with AND or OR.</summary>
    public RetentionCombineMode RetentionCombineMode { get; set; } = RetentionCombineMode.All;
    public bool VerifyAfterBackup { get; set; } = true;
    /// <summary>Use SHA-256 to detect changes (slower, more reliable).</summary>
    public bool UseSha256 { get; set; }
    public string? SmtpNotificationTo { get; set; }
    public DateTimeOffset? CreatedUtc { get; set; }
    public DateTimeOffset? UpdatedUtc { get; set; }
}

public sealed class JobStatusDto
{
    public string JobId { get; set; } = string.Empty;
    public JobRunState State { get; set; } = JobRunState.Idle;
    public DateTimeOffset? LastRunUtc { get; set; }
    public DateTimeOffset? NextRunUtc { get; set; }
    public double ProgressPercent { get; set; }
    public long BytesPerSecond { get; set; }
    public string? CurrentStage { get; set; }
    public string? LastError { get; set; }
}

public sealed class BackupPointDto
{
    public string Id { get; set; } = string.Empty;
    public string JobId { get; set; } = string.Empty;
    public BackupType Type { get; set; }
    public string? ParentId { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? CompletedUtc { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? ArchiveKey { get; set; }
    /// <summary>All archive keys when the archive was split into volumes (-v); first item is the main .7z.</summary>
    public List<string> ArchiveParts { get; set; } = new();
    public string? ArchiveSha256 { get; set; }
    public long? ArchiveSize { get; set; }
    /// <summary>Path layout used by this point's archive (old points default to Relative).</summary>
    public ArchivePathLayout ArchiveLayout { get; set; }
    /// <summary>
    /// For absolute archives built from a VSS snapshot: original volume root to the mounted
    /// volume root actually stored in the archive (for example "C:\" -> "Z:\").
    /// Empty for ordinary archives, whose paths need no translation.
    /// </summary>
    public Dictionary<string, string> ArchiveRoots { get; set; } = new();
    public string? Error { get; set; }
    public int FileCount { get; set; }
}

public sealed class ManifestEntryDto
{
    public string Path { get; set; } = string.Empty;
    /// <summary>Old path when ChangeKind == Renamed.</summary>
    public string? PreviousPath { get; set; }
    public string EntryType { get; set; } = "File";
    public long Size { get; set; }
    public DateTimeOffset? LastWriteUtc { get; set; }
    public string? Sha256 { get; set; }
    /// <summary>Added | Modified | Deleted | Renamed | Unchanged.</summary>
    public string ChangeKind { get; set; } = "Added";
}

public sealed class LogEntryDto
{
    public DateTimeOffset TimestampUtc { get; set; }
    public string Level { get; set; } = "Information";
    public string Message { get; set; } = string.Empty;
    public string? JobId { get; set; }
    public string? Exception { get; set; }
}

public sealed class RestoreRequestDto
{
    public string JobId { get; set; } = string.Empty;
    public string BackupPointId { get; set; } = string.Empty;
    /// <summary>Exact manifest paths to restore; null or empty means all files of the point.</summary>
    public List<string>? Files { get; set; }
    public string TargetDirectory { get; set; } = string.Empty;
    /// <summary>
    /// When true, files are restored to their original absolute paths and TargetDirectory is ignored.
    /// When false, the source root (e.g. "C") is recreated under TargetDirectory.
    /// </summary>
    public bool RestoreToOriginalLocation { get; set; }
    public ConflictPolicy ConflictPolicy { get; set; } = ConflictPolicy.Rename;
}

public sealed class RestoreProgressDto
{
    public string JobId { get; set; } = string.Empty;
    public double ProgressPercent { get; set; }
    public string? Stage { get; set; }
    public string? CurrentFile { get; set; }
    public int TotalFiles { get; set; }
    public int RestoredFiles { get; set; }
    public int SkippedFiles { get; set; }
    public bool IsRunning { get; set; }
    public bool Completed { get; set; }
    public string? Error { get; set; }
    public List<string> Warnings { get; set; } = new();
}

public sealed class TestConnectionResultDto
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public long? LatencyMs { get; set; }
}

public sealed class ServiceSettingsDto
{
    /// <summary>Effective temporary directory used by the service.</summary>
    public string WorkDirectory { get; set; } = string.Empty;
    /// <summary>Default directory under ProgramData, used when no custom folder is configured.</summary>
    public string DefaultWorkDirectory { get; set; } = string.Empty;
}

public sealed class VerifyResultDto
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
}
