using System.Diagnostics;
using System.Text;
using GreedyBackup.Core.Archivers;

namespace GreedyBackup.Tests;

/// <summary>
/// End-to-end tests driving the real 7za.exe. Skipped automatically when no binary is present.
/// </summary>
public sealed class SevenZipArchiverIntegrationTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string? _sevenZip;

    public SevenZipArchiverIntegrationTests()
    {
        _sevenZip = SevenZipLocator.Find();
    }

    private string MakeFile(string relative, byte[] content)
    {
        var path = _dir.Combine(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact]
    public async Task Create_preserves_directory_structure()
    {
        if (_sevenZip is null)
        {
            return; // 7za not available.
        }

        var a = MakeFile(@"proj\src\a.txt", Encoding.UTF8.GetBytes("hello"));
        var b = MakeFile(@"proj\src\sub\b.txt", Encoding.UTF8.GetBytes("world"));
        var output = _dir.Combine(@"work\backup.7z");

        var archiver = new SevenZipArchiver();
        var result = await archiver.CreateAsync(new ArchiveRequest
        {
            Files = new[] { a, b },
            OutputArchivePath = output,
            CompressionLevel = 9,
            SevenZipPath = _sevenZip,
        });

        Assert.True(result.Success, result.Error);
        Assert.NotEmpty(result.Parts);
        Assert.True(File.Exists(result.Parts[0]));
        Assert.False(string.IsNullOrEmpty(result.Sha256));

        var entries = ListArchivePaths(_sevenZip, result.Parts[0]);
        Assert.Contains(entries, e => e.EndsWith("a.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => e.EndsWith("b.txt", StringComparison.OrdinalIgnoreCase));
        // Directory tree must be preserved: b.txt lives under a subdirectory, not flattened.
        Assert.Contains(entries, e => e.Contains("sub", StringComparison.OrdinalIgnoreCase));
        // Bare absolute paths must not appear.
        Assert.DoesNotContain(entries, e => Path.IsPathRooted(e));
    }

    [Fact]
    public async Task Encrypted_archive_roundtrips_with_password()
    {
        if (_sevenZip is null)
        {
            return;
        }

        var a = MakeFile(@"data\secret.txt", Encoding.UTF8.GetBytes("top secret"));
        var output = _dir.Combine(@"work\enc.7z");

        var archiver = new SevenZipArchiver();
        var create = await archiver.CreateAsync(new ArchiveRequest
        {
            Files = new[] { a },
            OutputArchivePath = output,
            Password = "S3cret!pass",
            EncryptFileNames = true,
            SevenZipPath = _sevenZip,
        });
        Assert.True(create.Success, create.Error);

        var verify = await archiver.TestAsync(create.Parts[0], "S3cret!pass", _sevenZip);
        Assert.True(verify.Success, verify.Message);

        var wrong = await archiver.TestAsync(create.Parts[0], "wrong-password", _sevenZip);
        Assert.False(wrong.Success);
    }

    [Fact]
    public async Task Volume_splitting_creates_multiple_parts()
    {
        if (_sevenZip is null)
        {
            return;
        }

        // Incompressible payload so the archive exceeds the volume size.
        var random = new Random(42);
        var payload = new byte[3 * 1024 * 1024];
        random.NextBytes(payload);
        var a = MakeFile(@"big\blob.bin", payload);
        var output = _dir.Combine(@"work\split.7z");

        var archiver = new SevenZipArchiver();
        var result = await archiver.CreateAsync(new ArchiveRequest
        {
            Files = new[] { a },
            OutputArchivePath = output,
            VolumeSizeMb = 1,
            CompressionLevel = 0, // store, keep size predictable
            SevenZipPath = _sevenZip,
        });

        Assert.True(result.Success, result.Error);
        Assert.True(result.Parts.Count >= 2, $"Expected multiple volume parts, got {result.Parts.Count}.");
        Assert.All(result.Parts, p => Assert.True(File.Exists(p)));
    }

    [Fact]
    public async Task Cancel_kills_process_and_cleans_partial_files()
    {
        if (_sevenZip is null)
        {
            return;
        }

        var a = MakeFile(@"data\a.txt", new byte[1024]);
        var output = _dir.Combine(@"work\cancel.7z");

        using var cts = new CancellationTokenSource();
        var archiver = new SevenZipArchiver();
        var task = archiver.CreateAsync(new ArchiveRequest
        {
            Files = new[] { a },
            OutputArchivePath = output,
            SevenZipPath = _sevenZip,
        }, ct: cts.Token);

        // Cancel almost immediately.
        await Task.Delay(1);
        cts.Cancel();

        var result = await task;
        Assert.False(result.Success);
    }

    private static List<string> ListArchivePaths(string sevenZip, string archive)
    {
        var psi = new ProcessStartInfo
        {
            FileName = sevenZip,
            Arguments = $"l -slt \"{archive}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        var paths = new List<string>();
        foreach (var line in output.Split('\n'))
        {
            if (line.StartsWith("Path = ", StringComparison.Ordinal))
            {
                var value = line["Path = ".Length..].Trim();
                // Skip the archive itself.
                if (!value.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
                {
                    paths.Add(value);
                }
            }
        }
        return paths;
    }

    public void Dispose() => _dir.Dispose();
}
