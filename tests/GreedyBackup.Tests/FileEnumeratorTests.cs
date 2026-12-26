using GreedyBackup.Core.Files;

namespace GreedyBackup.Tests;

public sealed class FileEnumeratorTests : IDisposable
{
    private readonly TempDir _dir = new();

    public FileEnumeratorTests()
    {
        _dir.Write(@"a.txt", "a");
        _dir.Write(@"sub\b.txt", "b");
        _dir.Write(@"sub\c.tmp", "c");
        _dir.Write(@"bin\d.txt", "d");
        _dir.Write(@"docs\e.txt", "e");
    }

    [Fact]
    public void Include_and_exclude_masks_are_applied()
    {
        var files = new FileEnumerator().Enumerate(
            _dir.Root,
            includeMasks: new[] { "*.txt" },
            excludeMasks: new[] { "bin" });

        var names = files.Select(f => f.RelativePath).OrderBy(x => x).ToList();
        Assert.Equal(new[] { @"a.txt", @"docs\e.txt", @"sub\b.txt" }, names);
    }

    [Fact]
    public void Path_mask_matches_relative_path()
    {
        var files = new FileEnumerator().Enumerate(_dir.Root, includeMasks: new[] { @"docs\*.txt" });
        Assert.Single(files);
        Assert.Equal(@"docs\e.txt", files[0].RelativePath);
    }

    [Fact]
    public void Single_file_source_is_supported()
    {
        var file = _dir.Combine("a.txt");
        var files = new FileEnumerator().Enumerate(file);
        Assert.Single(files);
        Assert.Equal("a.txt", files[0].RelativePath);
    }

    [Fact]
    public void Missing_source_reports_warning()
    {
        var warnings = new List<string>();
        var files = new FileEnumerator().Enumerate(_dir.Combine("missing"), onWarning: warnings.Add);
        Assert.Empty(files);
        Assert.Single(warnings);
    }

    public void Dispose() => _dir.Dispose();
}
