using System.Text.Json;
using GreedyBackup.Contracts.Dto;
using Microsoft.Data.Sqlite;

namespace GreedyBackup.Core.Data;

public sealed class BackupPointRepository
{
    private const string SelectColumns = """
        bp.id, bp.job_id, bp.type, bp.parent_id, bp.started_utc, bp.completed_utc, bp.status,
        bp.archive_key, bp.archive_sha256, bp.archive_size, bp.error, bp.archive_parts,
        bp.file_count, bp.archive_layout, bp.archive_roots
        """;

    private readonly Database _db;

    public BackupPointRepository(Database db) => _db = db;

    public IReadOnlyList<BackupPointDto> GetByJob(string jobId)
    {
        var result = new List<BackupPointDto>();
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SelectColumns}
            FROM backup_points bp
            WHERE bp.job_id = $jobId
            ORDER BY bp.started_utc DESC;
            """;
        cmd.Parameters.AddWithValue("$jobId", jobId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(ReadPoint(reader));
        }
        return result;
    }

    public BackupPointDto? Get(string pointId)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SelectColumns}
            FROM backup_points bp
            WHERE bp.id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", pointId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadPoint(reader) : null;
    }

    /// <summary>Backup points that were still marked Running when the service stopped.</summary>
    public IReadOnlyList<BackupPointDto> GetRunning()
    {
        var result = new List<BackupPointDto>();
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SelectColumns}
            FROM backup_points bp
            WHERE bp.status = 'Running'
            ORDER BY bp.started_utc;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(ReadPoint(reader));
        }
        return result;
    }

    public BackupPointDto? GetLatestCompleted(string jobId)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SelectColumns}
            FROM backup_points bp
            WHERE bp.job_id = $jobId AND bp.status = 'Completed'
            ORDER BY bp.started_utc DESC
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$jobId", jobId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadPoint(reader) : null;
    }

    /// <summary>All archive keys referenced by stored points, used to avoid name collisions.</summary>
    public HashSet<string> GetArchiveKeys()
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT archive_key, archive_parts FROM backup_points;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0))
            {
                keys.Add(reader.GetString(0));
            }
            if (!reader.IsDBNull(1))
            {
                var parts = JsonSerializer.Deserialize<List<string>>(reader.GetString(1));
                if (parts is not null)
                {
                    foreach (var part in parts)
                    {
                        keys.Add(part);
                    }
                }
            }
        }
        return keys;
    }

    public void Upsert(BackupPointDto point)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO backup_points (id, job_id, type, parent_id, started_utc, completed_utc, status,
                                       archive_key, archive_sha256, archive_size, error, archive_parts, file_count, archive_layout, archive_roots)
            VALUES ($id, $jobId, $type, $parentId, $started, $completed, $status, $key, $sha, $size, $error, $parts, $fileCount, $layout, $roots)
            ON CONFLICT(id) DO UPDATE SET
                completed_utc = excluded.completed_utc,
                status = excluded.status,
                archive_key = excluded.archive_key,
                archive_sha256 = excluded.archive_sha256,
                archive_size = excluded.archive_size,
                error = excluded.error,
                archive_parts = excluded.archive_parts,
                file_count = excluded.file_count,
                archive_layout = excluded.archive_layout,
                archive_roots = excluded.archive_roots;
            """;
        cmd.Parameters.AddWithValue("$id", point.Id);
        cmd.Parameters.AddWithValue("$jobId", point.JobId);
        cmd.Parameters.AddWithValue("$type", point.Type.ToString());
        cmd.Parameters.AddWithValue("$parentId", (object?)point.ParentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$started", point.StartedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$completed", (object?)point.CompletedUtc?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$status", point.Status);
        cmd.Parameters.AddWithValue("$key", (object?)point.ArchiveKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sha", (object?)point.ArchiveSha256 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$size", (object?)point.ArchiveSize ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$error", (object?)point.Error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$parts",
            point.ArchiveParts.Count == 0 ? DBNull.Value : JsonSerializer.Serialize(point.ArchiveParts));
        cmd.Parameters.AddWithValue("$fileCount", point.FileCount);
        cmd.Parameters.AddWithValue("$layout", point.ArchiveLayout.ToString());
        cmd.Parameters.AddWithValue("$roots",
            point.ArchiveRoots.Count == 0 ? DBNull.Value : JsonSerializer.Serialize(point.ArchiveRoots));
        cmd.ExecuteNonQuery();
    }

    public void ReplaceManifest(string pointId, IEnumerable<ManifestEntryDto> entries)
    {
        using var connection = _db.Open();
        using var tx = connection.BeginTransaction();

        using (var del = connection.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM manifest_entries WHERE point_id = $pointId";
            del.Parameters.AddWithValue("$pointId", pointId);
            del.ExecuteNonQuery();
        }

        using var insert = connection.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO manifest_entries (point_id, path, previous_path, entry_type, size, last_write_utc, sha256, change_kind)
            VALUES ($pointId, $path, $prevPath, $type, $size, $lastWrite, $sha, $change);
            """;
        var pPoint = insert.Parameters.Add("$pointId", SqliteType.Text);
        var pPath = insert.Parameters.Add("$path", SqliteType.Text);
        var pPrevPath = insert.Parameters.Add("$prevPath", SqliteType.Text);
        var pType = insert.Parameters.Add("$type", SqliteType.Text);
        var pSize = insert.Parameters.Add("$size", SqliteType.Integer);
        var pLast = insert.Parameters.Add("$lastWrite", SqliteType.Text);
        var pSha = insert.Parameters.Add("$sha", SqliteType.Text);
        var pChange = insert.Parameters.Add("$change", SqliteType.Text);
        pPoint.Value = pointId;

        foreach (var e in entries)
        {
            pPath.Value = e.Path;
            pPrevPath.Value = (object?)e.PreviousPath ?? DBNull.Value;
            pType.Value = e.EntryType;
            pSize.Value = e.Size;
            pLast.Value = (object?)e.LastWriteUtc?.ToString("O") ?? DBNull.Value;
            pSha.Value = (object?)e.Sha256 ?? DBNull.Value;
            pChange.Value = e.ChangeKind;
            insert.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public IReadOnlyList<ManifestEntryDto> GetManifest(string pointId)
    {
        var result = new List<ManifestEntryDto>();
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT path, previous_path, entry_type, size, last_write_utc, sha256, change_kind
            FROM manifest_entries WHERE point_id = $pointId ORDER BY path;
            """;
        cmd.Parameters.AddWithValue("$pointId", pointId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new ManifestEntryDto
            {
                Path = reader.GetString(0),
                PreviousPath = reader.IsDBNull(1) ? null : reader.GetString(1),
                EntryType = reader.GetString(2),
                Size = reader.GetInt64(3),
                LastWriteUtc = reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4)),
                Sha256 = reader.IsDBNull(5) ? null : reader.GetString(5),
                ChangeKind = reader.GetString(6),
            });
        }
        return result;
    }

    public bool Delete(string pointId)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM backup_points WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", pointId);
        return cmd.ExecuteNonQuery() > 0;
    }

    private static BackupPointDto ReadPoint(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        JobId = r.GetString(1),
        Type = Enum.Parse<BackupType>(r.GetString(2)),
        ParentId = r.IsDBNull(3) ? null : r.GetString(3),
        StartedUtc = DateTimeOffset.Parse(r.GetString(4)),
        CompletedUtc = r.IsDBNull(5) ? null : DateTimeOffset.Parse(r.GetString(5)),
        Status = r.GetString(6),
        ArchiveKey = r.IsDBNull(7) ? null : r.GetString(7),
        ArchiveSha256 = r.IsDBNull(8) ? null : r.GetString(8),
        ArchiveSize = r.IsDBNull(9) ? null : r.GetInt64(9),
        Error = r.IsDBNull(10) ? null : r.GetString(10),
        ArchiveParts = r.IsDBNull(11)
            ? new List<string>()
            : JsonSerializer.Deserialize<List<string>>(r.GetString(11)) ?? new List<string>(),
        FileCount = r.GetInt32(12),
        ArchiveLayout = r.IsDBNull(13)
            ? ArchivePathLayout.Relative
            : Enum.Parse<ArchivePathLayout>(r.GetString(13)),
        ArchiveRoots = r.IsDBNull(14)
            ? new Dictionary<string, string>()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(14))
              ?? new Dictionary<string, string>(),
    };
}
