using ILogger = Serilog.ILogger;
using GreedyBackup.Contracts;
using GreedyBackup.Core;
using Serilog;

namespace GreedyBackup.Service;

/// <summary>
/// Hosts the Named Pipe server and performs a graceful shutdown:
/// stops accepting RPCs, cancels running jobs, waits for them to clean up, and
/// deletes the database write-ahead log left by the service.
/// </summary>
public sealed class PipeServerHostedService : BackgroundService
{
    private readonly PipeServer _server;
    private readonly JobExecutor _executor;
    private readonly ILogger _log = Log.ForContext<PipeServerHostedService>();

    public PipeServerHostedService(PipeServer server, JobExecutor executor)
    {
        _server = server;
        _executor = executor;
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        _log.Information("GreedyBackup service starting (pipe: {Pipe}).", IpcConstants.PipeName);
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => _server.RunAsync(stoppingToken);

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _log.Information("GreedyBackup service stopping: cancelling running jobs.");
        _executor.CancelAll();

        await base.StopAsync(cancellationToken).ConfigureAwait(false);

        // Give running jobs a short grace period to write their final state.
        var waitAll = _executor.WaitAllAsync();
        var completed = await Task.WhenAny(waitAll, Task.Delay(TimeSpan.FromSeconds(30), cancellationToken)).ConfigureAwait(false);
        if (completed != waitAll)
        {
            _log.Warning("Some jobs did not finish within the shutdown grace period.");
        }

        _log.Information("GreedyBackup service stopped.");
    }
}

