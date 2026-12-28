using GreedyBackup.Service;
using Serilog;

namespace GreedyBackup.Tests;

public sealed class ServiceFileLogTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Clear_deletes_current_and_rotated_files_and_logging_resumes()
    {
        var path = Path.Combine(_temp.Root, "service-.log");
        var fileLog = new ServiceFileLog(path);
        var logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Sink(fileLog)
            .CreateLogger();
        logger.Information("before clear");
        File.WriteAllText(Path.Combine(_temp.Root, "service-20200101.log"), "old");
        Assert.NotEmpty(Directory.GetFiles(_temp.Root, "service-*.log"));

        fileLog.Clear();

        Assert.Empty(Directory.GetFiles(_temp.Root, "service-*.log"));

        logger.Information("after clear");
        logger.Dispose();
        fileLog.Dispose();
        var reopened = Directory.GetFiles(_temp.Root, "service-*.log");
        Assert.Single(reopened);
        var text = File.ReadAllText(reopened[0]);
        Assert.Contains("after clear", text);
        Assert.DoesNotContain("before clear", text);

    }
}
