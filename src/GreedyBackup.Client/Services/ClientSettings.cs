using System.IO;
using System.Text.Json;

namespace GreedyBackup.Client.Services;

/// <summary>Per-user client preferences stored in %AppData%\GreedyBackup\client.json.</summary>
public sealed class ClientSettings
{
    public string Language { get; set; } = string.Empty; // empty = follow the system UI language
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GreedyBackup",
        "client.json");

    public static ClientSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<ClientSettings>(File.ReadAllText(FilePath)) ?? new ClientSettings();
            }
        }
        catch
        {
            // A corrupted settings file must never prevent the client from starting.
        }
        return new ClientSettings();
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Best effort: preferences are not critical.
        }
    }
}
