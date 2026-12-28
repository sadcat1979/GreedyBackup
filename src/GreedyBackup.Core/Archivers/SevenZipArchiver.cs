using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Core.Archivers;

/// <summary>
/// Creates and verifies 7z/zip archives by driving the external 7za.exe process.
///
/// Path strategy: 7-Zip strips drive letters from absolute paths, so the process is started
/// with its working directory set to the common ancestor of all source files and the file list
/// (@listfile, UTF-8 with BOM) contains paths relative to that base. The archive therefore
/// preserves the directory tree, and the manifest maps entries back to original paths.
///
/// Password strategy: 7za reads a password typed with -p from stdin on creation, but for the
/// test command it must NOT be passed with -p (it then auto-prompts and reads stdin). This keeps
/// the password out of the command line / process list.
/// </summary>
public sealed class SevenZipArchiver : IArchiver
{
    private static readonly Regex PercentRegex = new(@"(\d{1,3})%", RegexOptions.Compiled);

    private readonly ISevenZipProcessRunner _runner;

    public SevenZipArchiver(ISevenZipProcessRunner? runner = null)
    {
        _runner = runner ?? new DefaultSevenZipProcessRunner();
    }

    public async Task<ArchiveResult> CreateAsync(
        ArchiveRequest request,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (request.Files.Count == 0)
        {
            return new ArchiveResult { Success = false, Error = "No files to archive." };
        }

        // Single-drive sources are stored relative to their common base. Multi-drive sources
        // cannot share a base, so 7-Zip stores their full paths with -spf in the same archive.
        var baseDir = ArchivePaths.GetCommonBase(request.Files);
        var absolutePaths = baseDir is null;

        foreach (var file in request.Files)
        {
            if (!File.Exists(file))
            {
                return new ArchiveResult { Success = false, Error = $"File not found: {file}" };
            }
        }

        var outputDir = Path.GetDirectoryName(request.OutputArchivePath);
        if (string.IsNullOrEmpty(outputDir))
        {
            return new ArchiveResult { Success = false, Error = "Invalid output archive path." };
        }
        Directory.CreateDirectory(outputDir);

        // Free-space check: conservative estimate using the uncompressed size.
        var totalSize = request.Files.Sum(f => SafeLength(f));
        var available = GetAvailableFreeSpace(outputDir);
        if (available >= 0 && available < totalSize)
        {
            return new ArchiveResult
            {
                Success = false,
                Error = $"Not enough free space in {outputDir}: need ~{totalSize} bytes, have {available}.",
            };
        }

        var listFilePath = Path.Combine(outputDir, ".greedybackup-list-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            WriteListFile(listFilePath, request.Files, baseDir);

            var arguments = BuildArguments(request, baseDir, listFilePath);
            var stdin = BuildStdin(request);

            double lastPercent = -1;
            var result = await _runner.RunAsync(
                request.SevenZipPath,
                arguments,
                workingDirectory: baseDir ?? outputDir,
                stdinContent: stdin,
                onStdoutChunk: chunk =>
                {
                    var percent = ExtractLatestPercent(chunk, ref lastPercent);
                    if (percent >= 0 && progress is not null)
                    {
                        progress.Report(percent / 100.0);
                    }
                },
                ct);

            if (result.Cancelled)
            {
                CleanupParts(request.OutputArchivePath);
                return new ArchiveResult { Success = false, ExitCode = result.ExitCode, Error = "Cancelled." };
            }

            var parts = CollectParts(request.OutputArchivePath);
            var exitCode = result.ExitCode;

            if (exitCode == SevenZipExitCodes.Success)
            {
                var sha = ComputeSha256OfParts(parts);
                var size = parts.Sum(p => SafeLength(p));
                return new ArchiveResult
                {
                    Success = true,
                    ExitCode = exitCode,
                    ArchivePath = parts.Count > 0 ? parts[0] : request.OutputArchivePath,
                    Parts = parts,
                    TotalSize = size,
                    Sha256 = sha,
                    PathLayout = absolutePaths ? ArchivePathLayout.Absolute : ArchivePathLayout.Relative,
                };
            }

            if (exitCode == SevenZipExitCodes.Warning)
            {
                // Warning: archive created but with issues (e.g. some files skipped).
                var shaW = ComputeSha256OfParts(parts);
                return new ArchiveResult
                {
                    Success = true,
                    ExitCode = exitCode,
                    ArchivePath = parts.Count > 0 ? parts[0] : request.OutputArchivePath,
                    Parts = parts,
                    TotalSize = parts.Sum(p => SafeLength(p)),
                    Sha256 = shaW,
                    Warning = SummarizeStdErr(result.StdErr),
                    PathLayout = absolutePaths ? ArchivePathLayout.Absolute : ArchivePathLayout.Relative,
                };
            }

            CleanupParts(request.OutputArchivePath);
            return new ArchiveResult
            {
                Success = false,
                ExitCode = exitCode,
                Error = SummarizeStdErr(result.StdErr).Length > 0
                    ? SummarizeStdErr(result.StdErr)
                    : $"7za exited with code {exitCode}.",
            };
        }
        finally
        {
            TryDelete(listFilePath);
        }
    }

    public async Task<VerifyResult> TestAsync(
        string archivePath,
        string? password,
        string sevenZipPath = "7za.exe",
        CancellationToken ct = default)
    {
        if (!File.Exists(archivePath))
        {
            return new VerifyResult { Success = false, Message = $"Archive not found: {archivePath}" };
        }

        // For 't' we must NOT pass -p; 7za auto-detects encryption and reads the password from stdin.
        var arguments = new List<string> { "t", "-bso0", "-bse1", archivePath };
        var stdin = string.IsNullOrEmpty(password) ? null : password + "\r\n" + password + "\r\n";

        var result = await _runner.RunAsync(sevenZipPath, arguments, workingDirectory: null, stdinContent: stdin, onStdoutChunk: null, ct);

        if (result.Cancelled)
        {
            return new VerifyResult { Success = false, Message = "Cancelled." };
        }

        if (result.ExitCode == SevenZipExitCodes.Success)
        {
            return new VerifyResult { Success = true, Message = "Archive is intact." };
        }

        var message = SummarizeStdErr(result.StdErr);
        return new VerifyResult
        {
            Success = false,
            Message = string.IsNullOrEmpty(message) ? $"Verification failed (exit {result.ExitCode})." : message,
        };
    }

    public async Task<ExtractResult> ExtractAsync(
        string archivePath,
        string outputDirectory,
        string? password,
        string sevenZipPath = "7za.exe",
        CancellationToken ct = default)
    {
        if (!File.Exists(archivePath))
        {
            return new ExtractResult { Success = false, Error = $"Archive not found: {archivePath}" };
        }

        Directory.CreateDirectory(outputDirectory);

        // As with 't', the password is not passed on the command line: 7za asks for it and reads stdin.
        // For multi-volume archives the first volume is passed; 7za finds the other volumes next to it.
        var arguments = new List<string> { "x", "-o" + outputDirectory, "-y", "-bso0", "-bse1", archivePath };
        var stdin = string.IsNullOrEmpty(password) ? null : password + "\r\n" + password + "\r\n";

        var result = await _runner.RunAsync(sevenZipPath, arguments, workingDirectory: null, stdinContent: stdin, onStdoutChunk: null, ct);

        if (result.Cancelled)
        {
            return new ExtractResult { Success = false, ExitCode = result.ExitCode, Error = "Cancelled." };
        }

        if (result.ExitCode == SevenZipExitCodes.Success)
        {
            return new ExtractResult { Success = true, ExitCode = result.ExitCode };
        }

        if (result.ExitCode == SevenZipExitCodes.Warning)
        {
            return new ExtractResult
            {
                Success = true,
                ExitCode = result.ExitCode,
                Warning = SummarizeStdErr(result.StdErr),
            };
        }

        var message = SummarizeStdErr(result.StdErr);
        return new ExtractResult
        {
            Success = false,
            ExitCode = result.ExitCode,
            Error = string.IsNullOrEmpty(message) ? $"Extraction failed (exit {result.ExitCode})." : message,
        };
    }

    // ----- argument / stdin construction -----

    private static List<string> BuildArguments(ArchiveRequest request, string? baseDir, string listFilePath)
    {
        var args = new List<string>();
        var isZip = request.Format == ArchiveFormat.Zip;
        args.Add("a");
        args.Add(isZip ? "-tzip" : "-t7z");

        // Compression level.
        var level = Math.Clamp(request.CompressionLevel, 0, 9);
        args.Add(isZip ? $"-mx{level}" : $"-mx{level}");

        if (!isZip)
        {
            // LZMA2 dictionary size.
            args.Add($"-md{Math.Max(1, request.DictionarySizeMb)}m");
            if (request.Threads > 0)
            {
                args.Add($"-mmt{request.Threads}");
            }
            if (request.VolumeSizeMb > 0)
            {
                args.Add($"-v{request.VolumeSizeMb}m");
            }
        }

        // Encryption.
        if (!string.IsNullOrEmpty(request.Password))
        {
            args.Add("-p"); // prompt; password supplied via stdin
            if (!isZip && request.EncryptFileNames)
            {
                args.Add("-mhe=on");
            }
        }

        // Output routing: no normal stdout, progress to stdout, errors to stderr.
        args.Add("-bso0");
        args.Add("-bsp1");
        args.Add("-bse1");
        args.Add("-y"); // assume yes

        // Archive path (absolute) and file list.
        if (baseDir is null)
        {
            // Fully qualified paths: needed when sources span drives.
            args.Add("-spf");
        }
        args.Add(request.OutputArchivePath);
        args.Add("@" + listFilePath);
        return args;
    }

    private static string? BuildStdin(ArchiveRequest request)
    {
        if (string.IsNullOrEmpty(request.Password))
        {
            return null;
        }
        // 7-Zip may ask for the password once (test) or twice (create with confirmation).
        // Supplying it twice is safe: extra buffered input is ignored.
        return request.Password + "\r\n" + request.Password + "\r\n";
    }

    // ----- list file -----

    private static void WriteListFile(string listFilePath, IReadOnlyList<string> files, string? baseDir)
    {
        // UTF-8 with BOM so 7-Zip reads Unicode paths correctly.
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        using var writer = new StreamWriter(listFilePath, append: false, encoding);
        foreach (var file in files)
        {
            writer.WriteLine(baseDir is null ? file : ToRelative(baseDir, file));
        }
    }

    private static string ToRelative(string baseDir, string file)
    {
        try
        {
            return Path.GetRelativePath(baseDir, file);
        }
        catch
        {
            return file;
        }
    }

    // ----- parts / hashing -----

    private static IReadOnlyList<string> CollectParts(string outputArchivePath)
    {
        var dir = Path.GetDirectoryName(outputArchivePath)!;
        var name = Path.GetFileName(outputArchivePath);

        // Multi-volume: .001, .002, ...
        var volumes = Directory.Exists(dir)
            ? Directory.GetFiles(dir, name + ".*")
                .Where(f =>
                {
                    var fn = Path.GetFileName(f);
                    return fn.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase) &&
                           fn.Length > name.Length + 1 &&
                           fn[^3..].All(char.IsDigit);
                })
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : new List<string>();

        if (volumes.Count > 0)
        {
            return volumes;
        }

        return File.Exists(outputArchivePath) ? new[] { outputArchivePath } : Array.Empty<string>();
    }

    private static void CleanupParts(string outputArchivePath)
    {
        foreach (var part in CollectParts(outputArchivePath))
        {
            TryDelete(part);
        }
    }

    private static string ComputeSha256OfParts(IReadOnlyList<string> parts)
    {
        // Hash each part in fixed-size chunks. Loading the complete archive into a MemoryStream
        // fails for archives larger than ~2 GB ("Stream was too long").
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        foreach (var part in parts)
        {
            using var fs = new FileStream(
                part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            int read;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                hash.AppendData(buffer, 0, read);
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    // ----- helpers -----

    private static double ExtractLatestPercent(string chunk, ref double lastPercent)
    {
        var latest = lastPercent;
        foreach (Match m in PercentRegex.Matches(chunk))
        {
            if (double.TryParse(m.Groups[1].Value, out var value) && value is >= 0 and <= 100)
            {
                latest = value;
            }
        }
        lastPercent = latest;
        return latest < 0 ? -1 : latest;
    }

    private static long SafeLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch
        {
            return 0;
        }
    }

    private static long GetAvailableFreeSpace(string directory)
    {
        try
        {
            var root = Path.GetPathRoot(directory);
            if (string.IsNullOrEmpty(root))
            {
                return -1;
            }
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch
        {
            return -1;
        }
    }

    private static string SummarizeStdErr(string stdErr)
    {
        if (string.IsNullOrWhiteSpace(stdErr))
        {
            return string.Empty;
        }
        var lines = stdErr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith("7-Zip", StringComparison.OrdinalIgnoreCase))
            .Take(5);
        return string.Join(" | ", lines);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best effort.
        }
    }
}
