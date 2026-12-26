using GreedyBackup.Core;
using GreedyBackup.Core.Data;

namespace GreedyBackup.Service;

/// <summary>Stage 0 placeholder: initializes the database and reports liveness.</summary>
public sealed class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;

    public Worker(ILogger<Worker> logger)
    {
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        AppPaths.EnsureDirectories();
        var db = new Database();
        db.Initialize();
        _logger.LogInformation("GreedyBackupService started. Database: {Path}", db.DatabasePath);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }

        _logger.LogInformation("GreedyBackupService stopped.");
    }
}
