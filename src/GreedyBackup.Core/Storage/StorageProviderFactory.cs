using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Security;

namespace GreedyBackup.Core.Storage;

/// <summary>Creates storage providers from job configuration.</summary>
public sealed class StorageProviderFactory
{
    private readonly SecretStore? _secrets;

    public StorageProviderFactory(SecretStore? secrets = null) => _secrets = secrets;

    /// <summary>Secret name for a storage target's password.</summary>
    public static string PasswordSecretName(JobDto job, StorageTargetDto target)
        => $"job:{job.Id}:target:{target.Id}:password";

    /// <summary>Secret name for the job's archive password.</summary>
    public static string ArchivePasswordSecretName(string jobId) => $"job:{jobId}:archive";

    public IStorageProvider Create(JobDto job, StorageTargetDto target)
    {
        return target.Kind switch
        {
            StorageKind.LocalFolder => new LocalFolderStorageProvider(
                target.Location,
                retryCount: Math.Max(1, target.RetryCount),
                throttleKbps: target.ThrottleKbps),
            _ => throw new NotSupportedException(
                $"Storage kind {target.Kind} is not implemented yet (stage 5)."),
        };
    }

    public string? GetPassword(JobDto job, StorageTargetDto target)
    {
        if (_secrets is null || !target.HasPassword)
        {
            return null;
        }
        return _secrets.Get(PasswordSecretName(job, target));
    }

    public string? GetArchivePassword(string jobId) => _secrets?.Get(ArchivePasswordSecretName(jobId));
}
