namespace GreedyBackup.Core.Data;

/// <summary>Service-wide settings persisted in the SQLite "settings" table.</summary>
public static class ServiceSettings
{
    public const string WorkDirectoryKey = "work_directory";

    public static string? Get(Database db, string key)
    {
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $key";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    public static void Set(Database db, string key, string? value)
    {
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value ?? string.Empty);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Configured temporary directory, or the default under ProgramData when not set.</summary>
    public static string GetWorkDirectory(Database db)
    {
        var configured = Get(db, WorkDirectoryKey);
        return string.IsNullOrWhiteSpace(configured) ? AppPaths.WorkDirectory : configured;
    }

    /// <summary>Stores an absolute directory, or resets to the default when null/empty.</summary>
    public static void SetWorkDirectory(Database db, string? directory)
        => Set(db, WorkDirectoryKey, string.IsNullOrWhiteSpace(directory) ? null : directory);
}
