using System.Security.Cryptography;
using GreedyBackup.Core.Archivers;

namespace GreedyBackup.Tests;

public sealed class SevenZipArchiverTests : IDisposable
{
    private readonly TempDir _dir = new();

    private string MakeFile(string relative, string content = "x")
    {
        var path = _dir.Combine(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task CreateAsync_builds_expected_arguments_and_uses_common_base()
    {
        var a = MakeFile(@"data\a.txt");
        var b = MakeFile(@"data\sub\b.txt");
        var output = _dir.Combine(@"work\backup.7z");

        var stub = new StubSevenZipProcessRunner();
        var archiver = new SevenZipArchiver(stub);

        var result = await archiver.CreateAsync(new ArchiveRequest
        {
            Files = new[] { a, b },
            OutputArchivePath = output,
            Format = ArchiveFormat.SevenZip,
            CompressionLevel = 7,
            Threads = 4,
            DictionarySizeMb = 64,
            VolumeSizeMb = 100,
            Password = "secret",
            EncryptFileNames = true,
            SevenZipPath = "7za.exe",
        });

        Assert.True(result.Success);
        var args = stub.CapturedArguments!;
        Assert.Contains("a", args);
        Assert.Contains("-t7z", args);
        Assert.Contains("-mx7", args);
        Assert.Contains("-md64m", args);
        Assert.Contains("-mmt4", args);
        Assert.Contains("-v100m", args);
        Assert.Contains("-p", args);
        Assert.Contains("-mhe=on", args);
        Assert.Contains("-bsp1", args);
        Assert.Equal("secret\r\nsecret\r\n", stub.CapturedStdin);

        // Working directory must be the common ancestor of the two files' directories.
        // a is ...\data\a.txt, b is ...\data\sub\b.txt  =>  common base is ...\data
        var expectedBase = Path.GetDirectoryName(a)!;
        Assert.Equal(expectedBase, stub.CapturedWorkingDirectory);
    }

    [Fact]
    public async Task CreateAsync_listfile_contains_relative_paths()
    {
        var a = MakeFile(@"proj\src\a.txt");
        var b = MakeFile(@"proj\src\sub\b.txt");
        var output = _dir.Combine(@"work\backup.7z");

        var stub = new StubSevenZipProcessRunner();
        var archiver = new SevenZipArchiver(stub);

        await archiver.CreateAsync(new ArchiveRequest
        {
            Files = new[] { a, b },
            OutputArchivePath = output,
        });

        var list = (stub.CapturedListFileContent ?? string.Empty).Replace("\\", Path.DirectorySeparatorChar.ToString());
        // Common base is ...\proj\src, so entries are relative to it.
        Assert.Contains("a.txt", list);
        Assert.Contains("sub" + Path.DirectorySeparatorChar + "b.txt", list);
        // Absolute drive paths and segments above the common base must not leak into the list file.
        Assert.DoesNotContain(Path.GetPathRoot(a)!, list);
        Assert.DoesNotContain("proj", list);
    }

    [Fact]
    public async Task CreateAsync_reports_progress_from_stdout()
    {
        var a = MakeFile(@"data\a.txt");
        var output = _dir.Combine(@"work\backup.7z");

        var stub = new StubSevenZipProcessRunner
        {
            StdoutChunks = new[] { " 10% ", " 55% ", " 100% " },
        };
        var archiver = new SevenZipArchiver(stub);

        var reported = new List<double>();
        var progress = new DelegateProgress<double>(reported.Add);

        var result = await archiver.CreateAsync(
            new ArchiveRequest { Files = new[] { a }, OutputArchivePath = output },
            progress: progress);

        Assert.True(result.Success);
        Assert.Equal(new[] { 0.10, 0.55, 1.00 }, reported);
    }

    [Fact]
    public async Task CreateAsync_hashes_all_parts_as_one_stream_without_size_limit()
    {
        var a = MakeFile(@"data\a.txt");
        var output = _dir.Combine(@"work\split.7z");
        var part1 = RandomNumberGenerator.GetBytes((1 << 20) + 17);
        var part2 = RandomNumberGenerator.GetBytes((1 << 20) + 31);
        var runner = new WritingPartsSevenZipRunner(new Dictionary<string, byte[]>
        {
            [output + ".001"] = part1,
            [output + ".002"] = part2,
        });
        var archiver = new SevenZipArchiver(runner);

        var result = await archiver.CreateAsync(new ArchiveRequest
        {
            Files = new[] { a },
            OutputArchivePath = output,
        });

        Assert.True(result.Success, result.Error);
        Assert.Equal(2, result.Parts.Count);
        Assert.Equal(part1.Length + part2.Length, result.TotalSize);
        var expected = Convert.ToHexString(SHA256.HashData(part1.Concat(part2).ToArray())).ToLowerInvariant();
        Assert.Equal(expected, result.Sha256);
    }

    [Fact]
    public async Task CreateAsync_supports_multiple_drives_with_absolute_list_paths()
    {
        var a = MakeFile(@"data\a.txt");
        var otherRoot = DriveInfo.GetDrives()
            .FirstOrDefault(d => d.IsReady
                && !string.Equals(d.RootDirectory.FullName, Path.GetPathRoot(a), StringComparison.OrdinalIgnoreCase));
        if (otherRoot is null)
        {
            return; // A single-drive machine has no second root to test.
        }

        var otherDir = Path.Combine(otherRoot.RootDirectory.FullName, "GreedyBackupTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(otherDir);
        var b = Path.Combine(otherDir, "b.txt");
        File.WriteAllText(b, "other-drive");
        try
        {
            var stub = new StubSevenZipProcessRunner();
            var archiver = new SevenZipArchiver(stub);

            var result = await archiver.CreateAsync(new ArchiveRequest
            {
                Files = new[] { a, b },
                OutputArchivePath = _dir.Combine(@"work\backup.7z"),
            });

            Assert.True(result.Success, result.Error);
            Assert.Equal(GreedyBackup.Contracts.Dto.ArchivePathLayout.Absolute, result.PathLayout);
            Assert.Contains("-spf", stub.CapturedArguments!);
            var list = stub.CapturedListFileContent ?? string.Empty;
            Assert.Contains(a, list);
            Assert.Contains(b, list);
        }
        finally
        {
            Directory.Delete(otherDir, recursive: true);
        }
    }

    [Fact]
    public void ArchivePaths_maps_absolute_spf_entries_to_extraction_paths()
    {
        Assert.Null(ArchivePaths.GetCommonBase(new[] { @"C:\Data\a.txt", @"D:\Work\b.txt" }));
        Assert.Equal(Path.Combine("C_", "Data", "a.txt"), ArchivePaths.ToExtractedRelativePath(@"C:\Data\a.txt"));
        Assert.Equal(Path.Combine("D_", "Work", "b.txt"), ArchivePaths.ToExtractedRelativePath("D:/Work/b.txt"));
    }

    [Fact]
    public void ArchivePaths_maps_original_roots_to_vss_mount_roots()
    {
        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\"] = @"Z:\",
            [@"D:\"] = @"Y:\",
        };

        Assert.Equal(@"Z:\Users\Test\a.txt", ArchivePaths.MapArchivePath(@"C:\Users\Test\a.txt", roots));
        Assert.Equal(@"Y:\Work\b.txt", ArchivePaths.MapArchivePath(@"D:\Work\b.txt", roots));
        Assert.Equal(@"E:\other.txt", ArchivePaths.MapArchivePath(@"E:\other.txt", roots));
        Assert.Equal(@"C:\Users\Test\a.txt", ArchivePaths.MapArchivePath(@"C:\Users\Test\a.txt", null));
    }

    [Fact]
    public async Task CreateAsync_returns_error_when_file_missing()
    {
        var stub = new StubSevenZipProcessRunner();
        var archiver = new SevenZipArchiver(stub);

        var result = await archiver.CreateAsync(new ArchiveRequest
        {
            Files = new[] { _dir.Combine("does-not-exist.txt") },
            OutputArchivePath = _dir.Combine(@"work\backup.7z"),
        });

        Assert.False(result.Success);
        Assert.Contains("not found", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TestAsync_does_not_pass_p_switch()
    {
        var archive = MakeFile(@"work\backup.7z", "fake");
        var stub = new StubSevenZipProcessRunner();
        var archiver = new SevenZipArchiver(stub);

        var result = await archiver.TestAsync(archive, "secret");

        Assert.True(result.Success);
        var args = stub.CapturedArguments!;
        Assert.Contains("t", args);
        Assert.DoesNotContain("-p", args);
        Assert.Equal("secret\r\nsecret\r\n", stub.CapturedStdin);
    }

    public void Dispose() => _dir.Dispose();

    private sealed class WritingPartsSevenZipRunner : ISevenZipProcessRunner
    {
        private readonly IReadOnlyDictionary<string, byte[]> _parts;

        public WritingPartsSevenZipRunner(IReadOnlyDictionary<string, byte[]> parts) => _parts = parts;

        public Task<ProcessRunResult> RunAsync(
            string executable,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            string? stdinContent,
            Action<string>? onStdoutChunk,
            CancellationToken ct)
        {
            foreach (var (path, bytes) in _parts)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }
            return Task.FromResult(new ProcessRunResult { ExitCode = 0 });
        }
    }
}
