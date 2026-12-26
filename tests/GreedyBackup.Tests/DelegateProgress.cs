namespace GreedyBackup.Tests;

/// <summary>Synchronous IProgress&lt;T&gt; that invokes the callback directly (no sync-context posting).</summary>
public sealed class DelegateProgress<T> : IProgress<T>
{
    private readonly Action<T> _callback;

    public DelegateProgress(Action<T> callback) => _callback = callback;

    public void Report(T value) => _callback(value);
}
