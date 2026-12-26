using Alphaleonis.Win32.Vss;
using GreedyBackup.Core.Snapshots;

namespace GreedyBackup.Tests;

public sealed class SnapshotRetryPolicyTests
{
    [Fact]
    public void Retries_transient_failures_and_then_succeeds()
    {
        var attempts = 0;
        var retries = new List<int>();

        var result = SnapshotRetryPolicy.Execute(
            () =>
            {
                attempts++;
                if (attempts < 3)
                {
                    throw new TimeoutException("writer timeout");
                }
                return 42;
            },
            new SnapshotRetryOptions { MaxAttempts = 3, BaseDelay = TimeSpan.FromMilliseconds(1) },
            (attempt, _, _) => retries.Add(attempt));

        Assert.Equal(42, result);
        Assert.Equal(3, attempts);
        Assert.Equal(new[] { 1, 2 }, retries);
    }

    [Fact]
    public void Does_not_retry_non_transient_failures()
    {
        var attempts = 0;

        Assert.Throws<SnapshotException>(() => SnapshotRetryPolicy.Execute<int>(
            () =>
            {
                attempts++;
                throw new SnapshotException("permanent");
            },
            new SnapshotRetryOptions { MaxAttempts = 3, BaseDelay = TimeSpan.FromMilliseconds(1) }));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public void Rethrows_after_max_attempts()
    {
        var attempts = 0;

        Assert.Throws<TimeoutException>(() => SnapshotRetryPolicy.Execute<int>(
            () =>
            {
                attempts++;
                throw new TimeoutException("always");
            },
            new SnapshotRetryOptions { MaxAttempts = 3, BaseDelay = TimeSpan.FromMilliseconds(1) }));

        Assert.Equal(3, attempts);
    }

    [Fact]
    public void Recognizes_vss_writer_timeouts()
    {
        Assert.True(SnapshotRetryPolicy.IsRetryable(new VssTimeoutWriterException()));
        Assert.True(SnapshotRetryPolicy.IsRetryable(new VssFlushWritesTimeoutException()));
        Assert.True(SnapshotRetryPolicy.IsRetryable(new VssSnapshotSetInProgressException()));
        Assert.False(SnapshotRetryPolicy.IsRetryable(new VssBadStateException()));
    }
}
