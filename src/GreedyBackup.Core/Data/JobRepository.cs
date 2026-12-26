using System.Text.Json;
using GreedyBackup.Contracts.Dto;
using Microsoft.Data.Sqlite;

namespace GreedyBackup.Core.Data;

public sealed class JobRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly Database _db;

    public JobRepository(Database db) => _db = db;

    public IReadOnlyList<JobDto> GetAll()
    {
        var result = new List<JobDto>();
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT config_json FROM jobs ORDER BY name COLLATE NOCASE";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var job = JsonSerializer.Deserialize<JobDto>(reader.GetString(0), JsonOptions);
            if (job is not null)
            {
                result.Add(job);
            }
        }
        return result;
    }

    public JobDto? Get(string id)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT config_json FROM jobs WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        var json = cmd.ExecuteScalar() as string;
        return json is null ? null : JsonSerializer.Deserialize<JobDto>(json, JsonOptions);
    }

    public void Upsert(JobDto job)
    {
        var now = DateTimeOffset.UtcNow;
        job.CreatedUtc ??= now;
        job.UpdatedUtc = now;

        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO jobs (id, name, enabled, created_utc, updated_utc, config_json)
            VALUES ($id, $name, $enabled, $created, $updated, $json)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                enabled = excluded.enabled,
                updated_utc = excluded.updated_utc,
                config_json = excluded.config_json;
            """;
        cmd.Parameters.AddWithValue("$id", job.Id);
        cmd.Parameters.AddWithValue("$name", job.Name);
        cmd.Parameters.AddWithValue("$enabled", job.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$created", job.CreatedUtc.Value.ToString("O"));
        cmd.Parameters.AddWithValue("$updated", job.UpdatedUtc.Value.ToString("O"));
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(job, JsonOptions));
        cmd.ExecuteNonQuery();
    }

    public bool Delete(string id)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM jobs WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }
}
