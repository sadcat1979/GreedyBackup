using System.Text.Json;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Core.Data;

/// <summary>
/// Stores named storage destinations independently of jobs. Jobs keep a copy of the selected
/// destination configuration so existing job documents and backup points remain self-contained.
/// </summary>
public sealed class StorageRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly Database _db;

    public StorageRepository(Database db) => _db = db;

    public IReadOnlyList<StorageTargetDto> GetAll()
    {
        var result = new List<StorageTargetDto>();
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT config_json FROM storages ORDER BY name COLLATE NOCASE, id";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var storage = JsonSerializer.Deserialize<StorageTargetDto>(reader.GetString(0), JsonOptions);
            if (storage is not null)
            {
                result.Add(storage);
            }
        }
        return result;
    }

    public StorageTargetDto? Get(string id)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT config_json FROM storages WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        var json = cmd.ExecuteScalar() as string;
        return json is null ? null : JsonSerializer.Deserialize<StorageTargetDto>(json, JsonOptions);
    }

    public void Upsert(StorageTargetDto storage)
    {
        var now = DateTimeOffset.UtcNow;
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO storages (id, name, config_json, created_utc, updated_utc)
            VALUES ($id, $name, $json, $created, $updated)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                config_json = excluded.config_json,
                updated_utc = excluded.updated_utc;
            """;
        cmd.Parameters.AddWithValue("$id", storage.Id);
        cmd.Parameters.AddWithValue("$name", storage.Name);
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(storage, JsonOptions));
        cmd.Parameters.AddWithValue("$created", now.ToString("O"));
        cmd.Parameters.AddWithValue("$updated", now.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public bool Delete(string id)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM storages WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// Copies storage destinations embedded in jobs created by older builds into the shared
    /// repository. Existing shared entries are left untouched.
    /// </summary>
    public int ImportFromJobs()
    {
        var imported = 0;
        foreach (var job in new JobRepository(_db).GetAll())
        {
            foreach (var target in job.Targets)
            {
                if (string.IsNullOrWhiteSpace(target.Id) || Get(target.Id) is not null)
                {
                    continue;
                }

                Upsert(target);
                imported++;
            }
        }
        return imported;
    }
}
