using GreedyBackup.Core.Archivers;

namespace GreedyBackup.Tests;

/// <summary>Captures the 7za invocation and returns a configurable result.</summary>
public sealed class StubSevenZipProcessRunner : ISevenZipProcessRunner
{
    public string? CapturedExecutable { get; private set; }
    public IReadOnlyList<string>? CapturedArguments { get; private set; }
    public string? CapturedWorkingDirectory { get; private set; }
    public string? CapturedStdin { get; private set; }
    public string? CapturedListFileContent { get; private set; }

    public ProcessRunResult Result { get; set; } = new() { ExitCode = 0 };

    /// <summary>Optional stdout chunks to feed through the progress callback.</summary>
    public IReadOnlyList<string> StdoutChunks { get; set; } = Array.Empty<string>();

    public Task<ProcessRunResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        string? stdinContent,
        Action<string>? onStdoutChunk,
        CancellationToken ct)
    {
        CapturedExecutable = executable;
        CapturedArguments = arguments;
        CapturedWorkingDirectory = workingDirectory;
        CapturedStdin = stdinContent;

        // Capture the @listfile content while it still exists.
        var listArg = arguments.FirstOrDefault(a => a.StartsWith("@", StringComparison.Ordinal));
        if (listArg is not null)
        {
            var listPath = listArg[1..];
            CapturedListFileContent = File.Exists(listPath) ? File.ReadAllText(listPath) : null;
        }

        if (onStdoutChunk is not null)
        {
            foreach (var chunk in StdoutChunks)
            {
                onStdoutChunk(chunk);
            }
        }

        return Task.FromResult(Result);
    }
}
