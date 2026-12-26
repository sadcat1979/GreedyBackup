using System.Security.Cryptography;
using GreedyBackup.Core.Data;
using Microsoft.Data.Sqlite;

namespace GreedyBackup.Core.Security;

/// <summary>Stores DPAPI-protected secrets in SQLite (table "secrets").</summary>
public sealed class SecretStore
{
    private readonly Database _db;

    public SecretStore(Database db) => _db = db;

    public void Set(string name, string plainText)
    {
        var protectedBytes = DpapiProtector.Protect(plainText);
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO secrets (name, protected, updated_utc)
            VALUES ($name, $protected, $updated)
            ON CONFLICT(name) DO UPDATE SET
                protected = excluded.protected,
                updated_utc = excluded.updated_utc;
            """;
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.Add("$protected", SqliteType.Blob).Value = protectedBytes;
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public string? Get(string name)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT protected FROM secrets WHERE name = $name";
        cmd.Parameters.AddWithValue("$name", name);
        var value = cmd.ExecuteScalar();
        if (value is not byte[] bytes)
        {
            return null;
        }
        try
        {
            return DpapiProtector.Unprotect(bytes);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public bool Has(string name) => Get(name) is not null;

    public void Remove(string name)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM secrets WHERE name = $name";
        cmd.Parameters.AddWithValue("$name", name);
        cmd.ExecuteNonQuery();
    }
}
