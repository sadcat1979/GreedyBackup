using GreedyBackup.Core.Files;

namespace GreedyBackup.Core.Increments;

public interface IChangeDetector
{
    ChangeSet Detect(
        ManifestState? previous,
        IReadOnlyList<FileEntry> current,
        bool computeSha256,
        CancellationToken ct = default);
}
