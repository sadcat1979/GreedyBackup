using GreedyBackup.Core.Storage;

namespace GreedyBackup.Core.Storage;

/// <summary>Retries transient storage failures with exponential backoff.</summary>
public static class RetryHelper
{
    public static async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> action,
        int maxAttempts,
        TimeSpan baseDelay,
        Action<int, TimeSpan, Exception>? onRetry,
        CancellationToken ct)
    {
        var attempts = Math.Max(1, maxAttempts);
        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await action(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (attempt < attempts)
            {
                var delay = TimeSpan.FromMilliseconds(baseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
                onRetry?.Invoke(attempt, delay, ex);
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    public static Task ExecuteAsync(
        Func<CancellationToken, Task> action,
        int maxAttempts,
        TimeSpan baseDelay,
        Action<int, TimeSpan, Exception>? onRetry,
        CancellationToken ct)
        => ExecuteAsync<object?>(
            async token =>
            {
                await action(token).ConfigureAwait(false);
                return null;
            },
            maxAttempts,
            baseDelay,
            onRetry,
            ct);
}
