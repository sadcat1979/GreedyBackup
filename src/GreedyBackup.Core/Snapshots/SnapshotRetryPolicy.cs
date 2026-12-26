using Alphaleonis.Win32.Vss;

namespace GreedyBackup.Core.Snapshots;

public sealed class SnapshotRetryOptions
{
    public int MaxAttempts { get; init; } = 3;
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>
/// Retries snapshot creation on transient VSS failures (writer timeouts, snapshot set in progress).
/// </summary>
public static class SnapshotRetryPolicy
{
    public static T Execute<T>(
        Func<T> action,
        SnapshotRetryOptions? options = null,
        Action<int, TimeSpan, Exception>? onRetry = null,
        CancellationToken ct = default)
    {
        options ??= new SnapshotRetryOptions();
        var attempts = Math.Max(1, options.MaxAttempts);

        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return action();
            }
            catch (Exception ex) when (attempt < attempts && IsRetryable(ex))
            {
                var delay = TimeSpan.FromMilliseconds(options.BaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
                onRetry?.Invoke(attempt, delay, ex);
                Thread.Sleep(delay);
            }
        }
    }

    public static bool IsRetryable(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is VssFlushWritesTimeoutException
                or VssHoldWritesTimeoutException
                or VssTimeoutWriterException
                or VssTransactionFreezeTimeoutException
                or VssTransactionThawTimeoutException
                or VssSnapshotSetInProgressException
                or VssRetryableWriterException
                or VssPartialFailureWriterException
                or VssResyncInProgressException
                or TimeoutException)
            {
                return true;
            }
        }
        return false;
    }
}
