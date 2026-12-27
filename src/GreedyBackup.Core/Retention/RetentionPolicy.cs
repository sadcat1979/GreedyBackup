using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Core.Retention;

/// <summary>
/// Retention policy: keep at most N chains and/or chains younger than D days (0 = unlimited).
/// CombineMode controls whether both active limits are applied (All) or either one suffices (Any).
/// </summary>
public sealed class RetentionPolicy
{
    public int KeepChains { get; init; }
    public int KeepDays { get; init; }
    public RetentionCombineMode CombineMode { get; init; } = RetentionCombineMode.All;
}
