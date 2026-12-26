using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core;
using GreedyBackup.Core.Archivers;
using GreedyBackup.Core.Data;
using GreedyBackup.Core.Restore;
using GreedyBackup.Core.Security;
using GreedyBackup.Core.Snapshots;
using GreedyBackup.Core.Storage;
using GreedyBackup.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Serilog;
using Serilog.Events;

AppPaths.EnsureDirectories();

var logBuffer = new LogBuffer();

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .Enrich.FromLogContext()
    .WriteTo.File(
        Path.Combine(AppPaths.LogsDirectory, "service-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14,
        shared: true)
    .WriteTo.Sink(logBuffer)
    .WriteTo.EventLog(
        "GreedyBackup",
        manageEventSource: false,
        restrictedToMinimumLevel: LogEventLevel.Warning)
    .WriteTo.Console()
    .CreateLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);
    builder.Services.AddWindowsService(options =>
    {
        options.ServiceName = IpcConstants.ServiceName;
    });

    builder.Logging.ClearProviders();
    builder.Logging.AddSerilog(Log.Logger, dispose: true);

    var sevenZipPath = SevenZipLocator.Find() ?? "7za.exe";
    Log.Information("7-Zip binary: {Path}", sevenZipPath);

    builder.Services.AddSingleton<LogBuffer>(_ => logBuffer);
    builder.Services.AddSingleton(_ =>
    {
        var db = new Database();
        db.Initialize();
        return db;
    });
    builder.Services.AddSingleton<SecretStore>();
    builder.Services.AddSingleton<StorageProviderFactory>();
    builder.Services.AddSingleton<JobStatusRegistry>();
    builder.Services.AddSingleton<SnapshotRepository>();
    builder.Services.AddSingleton<IArchiver>(_ => new SevenZipArchiver());
    builder.Services.AddSingleton(_ => new SnapshotManager(
        primary: new AlphaVssProvider(),
        fallback: new WmiShadowCopyProvider(),
        repository: null,
        retry: new SnapshotRetryOptions(),
        log: message => Log.Information("{Snapshot}", message)));
    builder.Services.AddSingleton(sp => new SnapshotOrphanCleaner(
        sp.GetRequiredService<SnapshotRepository>(),
        log: message => Log.Information("{Snapshot}", message)));
    builder.Services.AddSingleton(sp => new JobRunner(
        sp.GetRequiredService<Database>(),
        sp.GetRequiredService<SnapshotManager>(),
        sp.GetRequiredService<IArchiver>(),
        sp.GetRequiredService<StorageProviderFactory>(),
        sp.GetRequiredService<JobStatusRegistry>(),
        sevenZipPath));
    builder.Services.AddSingleton<JobExecutor>();
    builder.Services.AddSingleton(sp => new RestoreEngine(
        sp.GetRequiredService<Database>(),
        sp.GetRequiredService<StorageProviderFactory>(),
        sp.GetRequiredService<IArchiver>(),
        sevenZipPath));
    builder.Services.AddSingleton<RestoreManager>();
    builder.Services.AddSingleton(sp => new BackupServiceApi(
        sp.GetRequiredService<Database>(),
        sp.GetRequiredService<SecretStore>(),
        sp.GetRequiredService<StorageProviderFactory>(),
        sp.GetRequiredService<JobStatusRegistry>(),
        sp.GetRequiredService<JobExecutor>(),
        sp.GetRequiredService<LogBuffer>(),
        sp.GetRequiredService<IArchiver>(),
        sp.GetRequiredService<RestoreManager>(),
        sevenZipPath));
    builder.Services.AddSingleton<IBackupServiceApi>(sp => sp.GetRequiredService<BackupServiceApi>());
    builder.Services.AddSingleton(sp =>
    {
        // The pipe ACL is mandatory for the installed service. When the exe is started manually
        // (console/debug mode) the developer can opt out with GREEDYBACKUP_NO_PIPE_ACL=1 to talk
        // to it from an account that is not a member of GreedyBackupUsers yet.
        var aclDisabled = !WindowsServiceHelpers.IsWindowsService()
            && Environment.GetEnvironmentVariable("GREEDYBACKUP_NO_PIPE_ACL") == "1";
        if (aclDisabled)
        {
            Log.Warning("Named pipe ACL is DISABLED (development mode, GREEDYBACKUP_NO_PIPE_ACL=1). Do not use for production.");
        }
        return new PipeServer(sp.GetRequiredService<IBackupServiceApi>(), IpcConstants.PipeName, useAcl: !aclDisabled);
    });

    builder.Services.AddHostedService<SchedulerWorker>();
    builder.Services.AddHostedService<PipeServerHostedService>();

    var host = builder.Build();
    host.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Service terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
