using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Increments;

namespace GreedyBackup.Tests;

public sealed class ManifestStateTests
{
    private static ManifestEntryDto E(string path, string kind, string? prev = null) => new()
    {
        Path = path,
        PreviousPath = prev,
        ChangeKind = kind,
        EntryType = "File",
        Size = 1,
    };

    [Fact]
    public void Apply_handles_add_modify_delete_and_rename()
    {
        var state = ManifestState.FromFull(new[]
        {
            E(@"C:\d\a.txt", ChangeKinds.Added),
            E(@"C:\d\b.txt", ChangeKinds.Added),
        });

        var next = state.Apply(new[]
        {
            E(@"C:\d\a.txt", ChangeKinds.Modified),
            E(@"C:\d\b.txt", ChangeKinds.Deleted),
            E(@"C:\d\c.txt", ChangeKinds.Added),
        });

        Assert.Equal(2, next.Entries.Count);
        Assert.True(next.Entries.ContainsKey(@"C:\d\a.txt"));
        Assert.True(next.Entries.ContainsKey(@"C:\d\c.txt"));
        Assert.False(next.Entries.ContainsKey(@"C:\d\b.txt"));

        var renamed = next.Apply(new[]
        {
            E(@"C:\d\c2.txt", ChangeKinds.Renamed, prev: @"C:\d\c.txt"),
        });

        Assert.False(renamed.Entries.ContainsKey(@"C:\d\c.txt"));
        Assert.True(renamed.Entries.ContainsKey(@"C:\d\c2.txt"));
    }

    [Fact]
    public void Keys_are_case_insensitive()
    {
        var state = ManifestState.FromFull(new[] { E(@"C:\Data\A.txt", ChangeKinds.Added) });
        Assert.True(state.Entries.ContainsKey(@"c:\data\a.txt"));
    }
}
