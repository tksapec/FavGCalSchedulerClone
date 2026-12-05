using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Tests;

public sealed class FileAppLoggerTests : IDisposable
{
    private readonly TestTempDirectory _temporaryFiles = new("renewal-file-app-logger");

    [Fact]
    public void LogError_WritesSafeTypeAndContextWithoutExceptionDetailsOrLineInjection()
    {
        var logDirectory = CreateLogDirectory();
        var logger = new FileAppLogger(
            logDirectory,
            () => new DateTimeOffset(2026, 7, 4, 12, 0, 0, TimeSpan.FromHours(9)));

        logger.LogError(new InvalidOperationException("access_token=synthetic-secret\nforged log entry"), "unit test context\r\nforged context");

        var logPath = Path.Combine(logDirectory, "app-2026-07-04.log");
        Assert.True(File.Exists(logPath));
        var text = File.ReadAllText(logPath);
        Assert.Contains("unit test context", text);
        Assert.DoesNotContain("synthetic-secret", text);
        Assert.Contains("InvalidOperationException", text);
        Assert.Equal(2, text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public void LogInfo_RotatesAtMaximumFileSize()
    {
        var logDirectory = CreateLogDirectory();
        var logger = new FileAppLogger(logDirectory, () => new DateTimeOffset(2026, 7, 4, 12, 0, 0, TimeSpan.Zero));
        var largeMessage = new string('x', 16 * 1024);
        for (var index = 0; index < 400; index++) logger.LogInfo(largeMessage);

        var logs = Directory.GetFiles(logDirectory, "app-*.log");
        Assert.InRange(logs.Length, 2, 5);
        Assert.All(logs, path => Assert.InRange(new FileInfo(path).Length, 1, 5 * 1024 * 1024));
    }

    [Fact]
    public void LogInfo_RemovesLogsOlderThanThirtyDays()
    {
        var logDirectory = CreateLogDirectory();
        Directory.CreateDirectory(logDirectory);
        var oldLog = Path.Combine(logDirectory, "app-2026-06-03.log");
        var recentLog = Path.Combine(logDirectory, "app-2026-06-04.log");
        File.WriteAllText(oldLog, "old");
        File.WriteAllText(recentLog, "recent");
        var logger = new FileAppLogger(
            logDirectory,
            () => new DateTimeOffset(2026, 7, 4, 12, 0, 0, TimeSpan.FromHours(9)));

        logger.LogInfo("hello");

        Assert.False(File.Exists(oldLog));
        Assert.True(File.Exists(recentLog));
        Assert.True(File.Exists(Path.Combine(logDirectory, "app-2026-07-04.log")));
    }

    public void Dispose() => _temporaryFiles.Dispose();

    private string CreateLogDirectory()
    {
        var directory = Path.Combine(_temporaryFiles.RootPath, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
