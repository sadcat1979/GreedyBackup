using GreedyBackup.Core.Files;
using GreedyBackup.Core.Increments;

namespace GreedyBackup.Tests;

public sealed class ChangeDetectorTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly MetadataChangeDetector _detector = new();

    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private List<FileEntry> Scan() => new FileEnumerator().Enumerate(_dir.Root).ToList();

    [Fact]
    public void First_run_marks_everything_added()
    {
        _dir.Write("a.txt", "a");
        _dir.Write("sub\\b.txt", "b");

        var set = _detector.Detect(null, Scan(), computeSha256: false);

        Assert.Equal(2, set.Added);
        Assert.Equal(0, set.Modified + set.Deleted + set.Renamed);
        Assert.All(set.Changes, c => Assert.Equal(ChangeKinds.Added, c.ChangeKind));
    }

    [Fact]
    public void Unchanged_files_produce_no_manifest_entries()
    {
        _dir.Write("a.txt", "a");
        var state = ManifestState.FromFull(_detector.Detect(null, Scan(), false).Changes);

        var set = _detector.Detect(state, Scan(), false);

        Assert.False(set.HasChanges);
        Assert.Equal(1, set.Unchanged);
    }

    [Fact]
    public void Modified_deleted_and_added_files_are_detected()
    {
        var a = _dir.Write("a.txt", "a");
        var b = _dir.Write("b.txt", "b");
        File.SetLastWriteTimeUtc(a, T0);
        File.SetLastWriteTimeUtc(b, T0);
        var state = ManifestState.FromFull(_detector.Detect(null, Scan(), false).Changes);

        File.WriteAllText(a, "a-modified");
        File.SetLastWriteTimeUtc(a, T0.AddHours(1));
        File.Delete(b);
        _dir.Write("c.txt", "c");

        var set = _detector.Detect(state, Scan(), false);

        Assert.Equal(1, set.Modified);
        Assert.Equal(1, set.Deleted);
        Assert.Equal(1, set.Added);
        Assert.Equal(0, set.Renamed);
        Assert.Contains(set.Changes, c => c.ChangeKind == ChangeKinds.Modified && c.Path == a);
        Assert.Contains(set.Changes, c => c.ChangeKind == ChangeKinds.Deleted && c.Path == b);
        Assert.Contains(set.Changes, c => c.ChangeKind == ChangeKinds.Added && c.Path.EndsWith("c.txt"));
    }

    [Fact]
    public void Rename_is_detected_and_not_counted_as_add_delete()
    {
        var oldPath = _dir.Write("a.txt", "same-content");
        File.SetLastWriteTimeUtc(oldPath, T0);
        var state = ManifestState.FromFull(_detector.Detect(null, Scan(), false).Changes);

        var newPath = _dir.Combine("renamed.txt");
        File.Move(oldPath, newPath);

        var set = _detector.Detect(state, Scan(), false);

        Assert.Equal(1, set.Renamed);
        Assert.Equal(0, set.Added);
        Assert.Equal(0, set.Deleted);
        var entry = Assert.Single(set.Changes);
        Assert.Equal(ChangeKinds.Renamed, entry.ChangeKind);
        Assert.Equal(newPath, entry.Path);
        Assert.Equal(oldPath, entry.PreviousPath);
    }

    [Fact]
    public void Sha256_detects_changes_invisible_to_metadata()
    {
        var a = _dir.Write("a.txt", "aaaa");
        File.SetLastWriteTimeUtc(a, T0);
        var state = ManifestState.FromFull(_detector.Detect(null, Scan(), computeSha256: true).Changes);

        File.WriteAllText(a, "bbbb");
        File.SetLastWriteTimeUtc(a, T0); // same size and timestamp

        var withoutHash = _detector.Detect(state, Scan(), computeSha256: false);
        var withHash = _detector.Detect(state, Scan(), computeSha256: true);

        Assert.Equal(0, withoutHash.Modified);
        Assert.Equal(1, withHash.Modified);
    }

    public void Dispose() => _dir.Dispose();
}
