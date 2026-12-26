namespace GreedyBackup.Core.Archivers;

/// <summary>7-Zip console exit codes.</summary>
public static class SevenZipExitCodes
{
    public const int Success = 0;
    public const int Warning = 1;
    public const int FatalError = 2;
    public const int CrcError = 3;
    public const int LockingError = 4;
    public const int WriteError = 5;
    public const int OpenError = 6;
    public const int UserError = 7;
    public const int MemoryError = 8;

    public static bool IsSuccess(int code) => code == Success;
    public static bool IsWarning(int code) => code == Warning;
    public static bool IsError(int code) => code >= FatalError;
}
