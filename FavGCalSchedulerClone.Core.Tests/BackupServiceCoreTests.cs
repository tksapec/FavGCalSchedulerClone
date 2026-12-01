using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class BackupServiceCoreTests
{
    [Fact]
    public async Task CreateAndRestoreBackup_RoundTripsSettingsAndEvents()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-core-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var backupPath = Path.Combine(directory, "backup.zip");

        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await source.SaveSettingsAsync(new AppSettings { StartupTabIndex = 4 });
            var start = new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.FromHours(9));
            await source.SaveEventAsync(new CalendarEvent
            {
                Id = "synthetic-backup-event",
                CalendarId = "primary",
                Title = "Synthetic backup fixture",
                Start = start,
                End = start.AddHours(1)
            });

            var service = new BackupService();
            var result = await service.CreateBackupAsync(sourcePath, backupPath);

            Assert.Equal(backupPath, result.BackupPath);
            var target = new CalendarRepository(targetPath);
            await target.InitializeAsync();
            await service.RestoreBackupAsync(backupPath, targetPath);

            Assert.Equal(4, (await target.LoadSettingsAsync()).StartupTabIndex);
            var restored = Assert.Single(await target.LoadEventsAsync(start.AddDays(-1), start.AddDays(1)));
            Assert.Equal("synthetic-backup-event", restored.Id);
            Assert.Equal("Synthetic backup fixture", restored.Title);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
