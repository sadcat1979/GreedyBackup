namespace GreedyBackup.Core.Retention;

/// <summary>Retention policy: keep at most N chains and/or chains younger than D days (0 = unlimited).</summary>
public sealed class RetentionPolicy
{
    public int KeepChains { get; init; }
    public int KeepDays { get; init; }
}
