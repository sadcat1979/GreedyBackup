using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GreedyBackup.Core.Data;

public sealed class SnapshotRecord
{
    public Guid SetId { get; init; }
    public string? JobId { get; init; }
    public string Provider { get; init; } = string.Empty;
    public DateTimeOffset CreatedUtc { get; init; }
    public Dictionary<string, string> Volumes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Tracks snapshot sets created by the service so that orphans can be removed on startup.
/// </summary>
public sealed class SnapshotRepository
{
    private readonly Database _db;

    public SnapshotRepository(Database db) => _db = db;

    public void Add(SnapshotRecord record)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO snapshot_sets (set_id, job_id, provider, created_utc, volumes_json)
            VALUES ($id, $jobId, $provider, $created, $volumes)
            ON CONFLICT(set_id) DO UPDATE SET
                job_id = excluded.job_id,
                provider = excluded.provider,
                created_utc = excluded.created_utc,
                volumes_json = excluded.volumes_json;
            """;
        cmd.Parameters.AddWithValue("$id", record.SetId.ToString("D"));
        cmd.Parameters.AddWithValue("$jobId", (object?)record.JobId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$provider", record.Provider);
        cmd.Parameters.AddWithValue("$created", record.CreatedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$volumes", JsonSerializer.Serialize(record.Volumes));
        cmd.ExecuteNonQuery();
    }

    public void Remove(Guid setId)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM snapshot_sets WHERE set_id = $id";
        cmd.Parameters.AddWithValue("$id", setId.ToString("D"));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<SnapshotRecord> GetAll()
    {
        var result = new List<SnapshotRecord>();
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT set_id, job_id, provider, created_utc, volumes_json FROM snapshot_sets ORDER BY created_utc";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var volumes = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(4))
                          ?? new Dictionary<string, string>();
            result.Add(new SnapshotRecord
            {
                SetId = Guid.Parse(reader.GetString(0)),
                JobId = reader.IsDBNull(1) ? null : reader.GetString(1),
                Provider = reader.GetString(2),
                CreatedUtc = DateTimeOffset.Parse(reader.GetString(3)),
                Volumes = new Dictionary<string, string>(volumes, StringComparer.OrdinalIgnoreCase),
            });
        }
        return result;
    }
}
