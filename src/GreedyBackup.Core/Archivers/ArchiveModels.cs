using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Core.Archivers;

public enum ArchiveFormat
{
    SevenZip = 0,
    Zip = 1,
}

public sealed class ArchiveRequest
{
    /// <summary>Absolute paths of the files to archive.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    /// <summary>Full path of the archive to create (without volume suffix).</summary>
    public required string OutputArchivePath { get; init; }

    public ArchiveFormat Format { get; init; } = ArchiveFormat.SevenZip;

    /// <summary>0..9 for 7-Zip (-mx0..-mx9). 0 = store.</summary>
    public int CompressionLevel { get; init; } = 5;

    /// <summary>Number of threads (-mmt). 0 = auto.</summary>
    public int Threads { get; init; }

    /// <summary>LZMA2 dictionary size in MB.</summary>
    public int DictionarySizeMb { get; init; } = 32;

    /// <summary>Split into volumes of this size in MB. 0 = single archive.</summary>
    public int VolumeSizeMb { get; init; }

    /// <summary>AES password. When null the archive is not encrypted.</summary>
    public string? Password { get; init; }

    /// <summary>Encrypt file names (-mhe=on). Only for 7z format.</summary>
    public bool EncryptFileNames { get; init; }

    /// <summary>Path to 7za.exe (or 7za for zip fallback).</summary>
    public string SevenZipPath { get; init; } = "7za.exe";
}

public sealed class ArchiveResult
{
    public required bool Success { get; init; }
    /// <summary>Exit code of the archiver process.</summary>
    public int ExitCode { get; init; }
    /// <summary>Path of the first (main) archive file.</summary>
    public string? ArchivePath { get; init; }
    /// <summary>All produced files, including volume parts (.001, .002, ...).</summary>
    public IReadOnlyList<string> Parts { get; init; } = Array.Empty<string>();
    public long TotalSize { get; init; }
    public string? Sha256 { get; init; }
    /// <summary>Warnings collected from stderr (exit code 1).</summary>
    public string? Warning { get; init; }
    public string? Error { get; init; }
    /// <summary>Path layout chosen for this archive (relative normally, absolute for multi-drive sources).</summary>
    public ArchivePathLayout PathLayout { get; init; } = ArchivePathLayout.Relative;
}

public sealed class VerifyResult
{
    public required bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed class ExtractResult
{
    public required bool Success { get; init; }
    public int ExitCode { get; init; }
    public string? Warning { get; init; }
    public string? Error { get; init; }
}
