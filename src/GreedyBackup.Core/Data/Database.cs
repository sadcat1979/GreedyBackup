using Microsoft.Data.Sqlite;

namespace GreedyBackup.Core.Data;

/// <summary>
/// SQLite storage for job definitions, backup points (manifests) and settings.
/// Thread-safe: every call opens its own pooled connection.
/// </summary>
public sealed class Database
{
    private readonly string _connectionString;

    public string DatabasePath { get; }

    public Database(string? databasePath = null)
    {
        DatabasePath = databasePath ?? AppPaths.DatabasePath;
        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            ForeignKeys = true,
            DefaultTimeout = 30,
        }.ToString();
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    public void Initialize()
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = Schema;
        cmd.ExecuteNonQuery();
    }

    public const string Schema = """
        CREATE TABLE IF NOT EXISTS jobs (
            id           TEXT PRIMARY KEY,
            name         TEXT NOT NULL,
            enabled      INTEGER NOT NULL DEFAULT 1,
            created_utc  TEXT NOT NULL,
            updated_utc  TEXT NOT NULL,
            config_json  TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS backup_points (
            id              TEXT PRIMARY KEY,
            job_id          TEXT NOT NULL REFERENCES jobs(id) ON DELETE CASCADE,
            type            TEXT NOT NULL,
            parent_id       TEXT NULL,
            started_utc     TEXT NOT NULL,
            completed_utc   TEXT NULL,
            status          TEXT NOT NULL,
            archive_key     TEXT NULL,
            archive_parts   TEXT NULL,
            archive_sha256  TEXT NULL,
            archive_size    INTEGER NULL,
            error           TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_backup_points_job_started ON backup_points(job_id, started_utc);

        CREATE TABLE IF NOT EXISTS manifest_entries (
            point_id        TEXT NOT NULL REFERENCES backup_points(id) ON DELETE CASCADE,
            path            TEXT NOT NULL,
            previous_path   TEXT NULL,
            entry_type      TEXT NOT NULL,
            size            INTEGER NOT NULL,
            last_write_utc  TEXT NULL,
            sha256          TEXT NULL,
            change_kind     TEXT NOT NULL,
            PRIMARY KEY (point_id, path)
        );

        CREATE TABLE IF NOT EXISTS settings (
            key    TEXT PRIMARY KEY,
            value  TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS secrets (
            name        TEXT PRIMARY KEY,
            protected   BLOB NOT NULL,
            updated_utc TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS snapshot_sets (
            set_id        TEXT PRIMARY KEY,
            job_id        TEXT NULL,
            provider      TEXT NOT NULL,
            created_utc   TEXT NOT NULL,
            volumes_json  TEXT NOT NULL
        );
        """;
}
