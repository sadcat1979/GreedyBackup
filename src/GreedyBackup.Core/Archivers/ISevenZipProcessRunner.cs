namespace GreedyBackup.Core.Archivers;

/// <summary>Result of running an external archiver process.</summary>
public sealed class ProcessRunResult
{
    public required int ExitCode { get; init; }
    public string StdOut { get; init; } = string.Empty;
    public string StdErr { get; init; } = string.Empty;
    /// <summary>True when the process was killed due to cancellation.</summary>
    public bool Cancelled { get; init; }
}

/// <summary>
/// Abstraction over the external 7za.exe process so the archiver can be unit-tested
/// with a stub instead of a real binary.
/// </summary>
public interface ISevenZipProcessRunner
{
    /// <param name="onStdoutChunk">Receives raw stdout chunks. 7-Zip progress (-bsp1) uses
    /// carriage returns, so chunks are not line-delimited; the caller parses percentages.</param>
    Task<ProcessRunResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        string? stdinContent,
        Action<string>? onStdoutChunk,
        CancellationToken ct);
}
