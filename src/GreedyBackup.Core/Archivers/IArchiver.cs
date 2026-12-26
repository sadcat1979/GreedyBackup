namespace GreedyBackup.Core.Archivers;

public interface IArchiver
{
    Task<ArchiveResult> CreateAsync(
        ArchiveRequest request,
        IProgress<double>? progress = null,
        CancellationToken ct = default);

    Task<VerifyResult> TestAsync(
        string archivePath,
        string? password,
        string sevenZipPath = "7za.exe",
        CancellationToken ct = default);

    /// <summary>Extracts the archive (including all volumes next to it) into outputDirectory.</summary>
    Task<ExtractResult> ExtractAsync(
        string archivePath,
        string outputDirectory,
        string? password,
        string sevenZipPath = "7za.exe",
        CancellationToken ct = default);
}
