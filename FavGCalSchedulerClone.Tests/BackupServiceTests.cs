using System.IO.Compression;
using System.Text.Json;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Tests;

public sealed class BackupServiceTests : IDisposable
{
    [Fact]
    public async Task CreateBackupAsync_RejectsDatabaseAsDestination()
    {
        var directory = CreateTempDirectory();
        var dbPath = Path.Combine(directory, "calendar.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new BackupService().CreateBackupAsync(dbPath, dbPath));
        Assert.True(File.Exists(dbPath));
        await repository.LoadSettingsAsync();
    }

    [Theory]
    [InlineData("")]
    [InlineData("-wal")]
    [InlineData("-shm")]
    [InlineData("-journal")]
    public void OutputPathGuard_RejectsDatabaseAndSidecars(string suffix)
    {
        var databasePath = Path.Combine(CreateTempDirectory(), "calendar.db");
        Assert.Throws<InvalidOperationException>(() => OutputPathGuard.EnsureSafe(databasePath + suffix, databasePath));
    }

    [Fact]
    public void OutputPathGuard_RejectsConfiguredCredentialPath()
    {
        var directory = CreateTempDirectory();
        var databasePath = Path.Combine(directory, "calendar.db");
        var credentialPath = Path.Combine(directory, "synthetic-client.json");
        Assert.Throws<InvalidOperationException>(() => OutputPathGuard.EnsureSafe(credentialPath, databasePath, credentialPath));
    }

    [Fact]
    public void OutputPathGuard_RejectsExtendedPathForDatabase()
    {
        var databasePath = Path.Combine(CreateTempDirectory(), "calendar.db");
        Assert.Throws<InvalidOperationException>(() => OutputPathGuard.EnsureSafe(@"\\?\" + databasePath, databasePath));
    }

    [Fact]
    public void OutputPathGuard_RejectsExtendedUncForDatabase()
    {
        const string databasePath = @"\\synthetic.invalid\share\calendar.db";
        Assert.Throws<InvalidOperationException>(() => OutputPathGuard.EnsureSafe(
            @"\\?\UNC\synthetic.invalid\share\calendar.db", databasePath));
    }

    [Fact]
    public void OutputPathGuard_RejectsDeviceNamespace()
    {
        var databasePath = Path.Combine(CreateTempDirectory(), "calendar.db");
        Assert.Throws<InvalidOperationException>(() => OutputPathGuard.EnsureSafe(@"\\.\PhysicalDrive0", databasePath));
    }

    [Fact]
    public void OutputPathGuard_RejectsDirectorySymbolicLink()
    {
        var directory = CreateTempDirectory();
        var target = Path.Combine(directory, "target");
        var link = Path.Combine(directory, "link");
        Directory.CreateDirectory(target);
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(link);
        start.ArgumentList.Add(target);
        using var process = System.Diagnostics.Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        try
        {
            Assert.Throws<InvalidOperationException>(() => OutputPathGuard.EnsureSafe(
                Path.Combine(link, "out.csv"), Path.Combine(target, "calendar.db")));
            Assert.Throws<InvalidOperationException>(() => OutputPathGuard.EnsureSafe(
                Path.Combine(target, "out.csv"), Path.Combine(link, "calendar.db")));
            Assert.Throws<InvalidOperationException>(() => OutputPathGuard.EnsureSafe(
                Path.Combine(target, "out.csv"), Path.Combine(target, "calendar.db"), Path.Combine(link, "client.json")));
        }
        finally { Directory.Delete(link); }
    }
    private readonly TestTempDirectory _temporaryFiles = new("renewal-backup-service");

    [Fact]
    public async Task CreateBackupAsync_WritesDatabaseAndManifest()
    {
        var directory = CreateTempDirectory();
        var dbPath = Path.Combine(directory, "calendar.db");
        var zipPath = Path.Combine(directory, "backup.zip");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 2 });
        var service = new BackupService();

        await service.CreateBackupAsync(dbPath, zipPath);

        using var archive = ZipFile.OpenRead(zipPath);
        Assert.NotNull(archive.GetEntry(BackupService.DatabaseEntryName));
        var manifestEntry = archive.GetEntry(BackupService.ManifestEntryName);
        Assert.NotNull(manifestEntry);
        await using var manifestStream = manifestEntry!.Open();
        var manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(manifestStream);
        Assert.NotNull(manifest);
        Assert.Equal("FavGCalSchedulerClone", manifest!.ApplicationName);
        Assert.Equal(BackupService.FormatVersion, manifest.FormatVersion);
    }

    [Fact]
    public async Task CreateBackupAsync_HandlesDatabasePathContainingSemicolon()
    {
        var directory = CreateTempDirectory();
        var dbPath = Path.Combine(directory, "calendar;semi.db");
        var zipPath = Path.Combine(directory, "backup.zip");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 3 });

        await new BackupService().CreateBackupAsync(dbPath, zipPath);

        using var archive = ZipFile.OpenRead(zipPath);
        var dbEntry = archive.GetEntry(BackupService.DatabaseEntryName);
        Assert.NotNull(dbEntry);
        var restoredDbPath = Path.Combine(directory, "restored;semi.db");
        await using (var entryStream = dbEntry!.Open())
        await using (var restored = new FileStream(restoredDbPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await entryStream.CopyToAsync(restored);
        }

        var restoredSettings = await new CalendarRepository(restoredDbPath).LoadSettingsAsync();
        Assert.Equal(3, restoredSettings.StartupTabIndex);
    }

    [Fact]
    public async Task RestoreBackupAsync_RestoresDatabaseAndBacksUpExistingDatabase()
    {
        var directory = CreateTempDirectory();
        var sourceDbPath = Path.Combine(directory, "source.db");
        var targetDbPath = Path.Combine(directory, "calendar.db");
        var zipPath = Path.Combine(directory, "backup.zip");
        var sourceRepository = new CalendarRepository(sourceDbPath);
        await sourceRepository.InitializeAsync();
        await sourceRepository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 2 });
        var targetRepository = new CalendarRepository(targetDbPath);
        await targetRepository.InitializeAsync();
        await targetRepository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 1 });
        var service = new BackupService();
        await service.CreateBackupAsync(sourceDbPath, zipPath);

        var result = await service.RestoreBackupAsync(zipPath, targetDbPath);
        var restoredRepository = new CalendarRepository(targetDbPath);
        var restoredSettings = await restoredRepository.LoadSettingsAsync();

        Assert.Equal(2, restoredSettings.StartupTabIndex);
        Assert.False(string.IsNullOrWhiteSpace(result.PreviousDatabaseBackupPath));
        Assert.True(File.Exists(result.PreviousDatabaseBackupPath));
        var rollbackRepository = new CalendarRepository(result.PreviousDatabaseBackupPath);
        var rollbackSettings = await rollbackRepository.LoadSettingsAsync();
        Assert.Equal(1, rollbackSettings.StartupTabIndex);
    }

    [Fact]
    public async Task RestoreBackupAsync_UsesUniqueRollbackPathForRapidRestores()
    {
        var directory = CreateTempDirectory();
        var sourceDbPath = Path.Combine(directory, "source.db");
        var targetDbPath = Path.Combine(directory, "calendar.db");
        var zipPath = Path.Combine(directory, "backup.zip");
        var sourceRepository = new CalendarRepository(sourceDbPath);
        await sourceRepository.InitializeAsync();
        await sourceRepository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 2 });
        var targetRepository = new CalendarRepository(targetDbPath);
        await targetRepository.InitializeAsync();
        await targetRepository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 1 });
        var service = new BackupService();
        await service.CreateBackupAsync(sourceDbPath, zipPath);

        var first = await service.RestoreBackupAsync(zipPath, targetDbPath);
        var second = await service.RestoreBackupAsync(zipPath, targetDbPath);

        Assert.NotEqual(first.PreviousDatabaseBackupPath, second.PreviousDatabaseBackupPath);
        Assert.True(File.Exists(first.PreviousDatabaseBackupPath));
        Assert.True(File.Exists(second.PreviousDatabaseBackupPath));
    }

    [Fact]
    public async Task RestoreBackupAsync_RejectsInvalidZip()
    {
        var directory = CreateTempDirectory();
        var zipPath = Path.Combine(directory, "invalid.zip");
        var targetDbPath = Path.Combine(directory, "calendar.db");
        using (ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => new BackupService().RestoreBackupAsync(zipPath, targetDbPath));
    }

    [Fact]
    public async Task RestoreBackupAsync_RejectsUnsupportedManifestWithoutReplacingCurrentDatabase()
    {
        var directory = CreateTempDirectory();
        var zipPath = Path.Combine(directory, "wrong-app.zip");
        var targetDbPath = Path.Combine(directory, "calendar.db");
        var targetRepository = new CalendarRepository(targetDbPath);
        await targetRepository.InitializeAsync();
        await targetRepository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 4 });
        await CreateBackupZipAsync(zipPath, targetDbPath, new BackupManifest("OtherApp", BackupService.FormatVersion, DateTimeOffset.Now, "calendar.db"));

        await Assert.ThrowsAsync<InvalidDataException>(() => new BackupService().RestoreBackupAsync(zipPath, targetDbPath));

        var settings = await new CalendarRepository(targetDbPath).LoadSettingsAsync();
        Assert.Equal(4, settings.StartupTabIndex);
    }

    [Fact]
    public async Task RestoreBackupAsync_RejectsInvalidSqliteWithoutReplacingCurrentDatabase()
    {
        var directory = CreateTempDirectory();
        var zipPath = Path.Combine(directory, "invalid-db.zip");
        var targetDbPath = Path.Combine(directory, "calendar.db");
        var invalidDbPath = Path.Combine(directory, "not-sqlite.db");
        await File.WriteAllTextAsync(invalidDbPath, "not sqlite");
        var targetRepository = new CalendarRepository(targetDbPath);
        await targetRepository.InitializeAsync();
        await targetRepository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 5 });
        await CreateBackupZipAsync(zipPath, invalidDbPath, new BackupManifest("FavGCalSchedulerClone", BackupService.FormatVersion, DateTimeOffset.Now, "not-sqlite.db"));

        await Assert.ThrowsAsync<InvalidDataException>(() => new BackupService().RestoreBackupAsync(zipPath, targetDbPath));

        var settings = await new CalendarRepository(targetDbPath).LoadSettingsAsync();
        Assert.Equal(5, settings.StartupTabIndex);
    }

    [Fact]
    public async Task RestoreBackupAsync_RejectsDatabaseMissingRequiredTables()
    {
        var directory = CreateTempDirectory();
        var zipPath = Path.Combine(directory, "missing-tables.zip");
        var targetDbPath = Path.Combine(directory, "calendar.db");
        var incompleteDbPath = Path.Combine(directory, "incomplete.db");
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = incompleteDbPath }.ToString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE events (id TEXT PRIMARY KEY);";
            await command.ExecuteNonQueryAsync();
        }

        var targetRepository = new CalendarRepository(targetDbPath);
        await targetRepository.InitializeAsync();
        await CreateBackupZipAsync(zipPath, incompleteDbPath, new BackupManifest("FavGCalSchedulerClone", BackupService.FormatVersion, DateTimeOffset.Now, "incomplete.db"));

        await Assert.ThrowsAsync<InvalidDataException>(() => new BackupService().RestoreBackupAsync(zipPath, targetDbPath));
    }

    [Fact]
    public async Task RestoreBackupAsync_RejectsMalformedReminderAttemptBeforeReplacingCurrentDatabase()
    {
        var directory = CreateTempDirectory();
        var sourceDbPath = Path.Combine(directory, "source.db");
        var targetDbPath = Path.Combine(directory, "calendar.db");
        var zipPath = Path.Combine(directory, "malformed-reminder-ledger.zip");
        var sourceRepository = new CalendarRepository(sourceDbPath);
        await sourceRepository.InitializeAsync();
        var malformedAttempt = new ReminderDeliveryAttempt(
            "occurrence-key", "", "source-event", 1, "title", "date",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1), DateTimeOffset.UtcNow.AddHours(1),
            10, "primary", false, ReminderDeliveryAttemptState.Delivered, 1,
            DateTimeOffset.UtcNow, null);
        var attemptsJson = JsonSerializer.Serialize(new Dictionary<string, ReminderDeliveryAttempt>
        {
            [malformedAttempt.OccurrenceKey] = malformedAttempt
        });
        await using (var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = sourceDbPath }.ToString()))
        {
            await source.OpenAsync();
            await using var command = source.CreateCommand();
            command.CommandText = "INSERT INTO settings (key, value) VALUES ('reminder:attempts', $value)";
            command.Parameters.AddWithValue("$value", attemptsJson);
            await command.ExecuteNonQueryAsync();
        }

        var targetRepository = new CalendarRepository(targetDbPath);
        await targetRepository.InitializeAsync();
        await targetRepository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 6 });
        await new BackupService().CreateBackupAsync(sourceDbPath, zipPath);

        await Assert.ThrowsAsync<InvalidDataException>(() => new BackupService().RestoreBackupAsync(zipPath, targetDbPath));

        Assert.Equal(6, (await new CalendarRepository(targetDbPath).LoadSettingsAsync()).StartupTabIndex);
    }

    [Fact]
    public async Task RestoreAllCalendarsAsync_ReloadsSettingsAndEvents()
    {
        var directory = CreateTempDirectory();
        var currentDbPath = Path.Combine(directory, "current.db");
        var backupSourceDbPath = Path.Combine(directory, "source.db");
        var zipPath = Path.Combine(directory, "backup.zip");

        var currentRepository = new CalendarRepository(currentDbPath);
        await currentRepository.InitializeAsync();
        await currentRepository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 1 });

        var sourceRepository = new CalendarRepository(backupSourceDbPath);
        await sourceRepository.InitializeAsync();
        await sourceRepository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 3 });
        await sourceRepository.SaveEventAsync(new CalendarEvent
        {
            Title = "restored",
            CalendarId = "primary",
            Start = new DateTimeOffset(DateTime.Today),
            End = new DateTimeOffset(DateTime.Today.AddDays(1)),
            IsAllDay = true
        });
        await new BackupService().CreateBackupAsync(backupSourceDbPath, zipPath);

        var viewModel = new MainViewModel(currentRepository, new GoogleCalendarSyncService(currentRepository));
        await viewModel.InitializeAsync();
        await viewModel.RestoreAllCalendarsAsync(zipPath);

        Assert.Equal(3, viewModel.StartupTabIndex);
        Assert.Equal(3, viewModel.SelectedTabIndex);
        Assert.Contains(viewModel.CalendarDays.SelectMany(day => day.Events), item => item.Title == "restored");
    }

    public void Dispose() => _temporaryFiles.Dispose();

    private string CreateTempDirectory()
    {
        var directory = Path.Combine(_temporaryFiles.RootPath, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task CreateBackupZipAsync(string zipPath, string databasePath, BackupManifest manifest)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var dbEntry = archive.CreateEntry(BackupService.DatabaseEntryName);
        await using (var source = new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        await using (var destination = dbEntry.Open())
        {
            await source.CopyToAsync(destination);
        }

        var manifestEntry = archive.CreateEntry(BackupService.ManifestEntryName);
        await using var manifestStream = manifestEntry.Open();
        await JsonSerializer.SerializeAsync(manifestStream, manifest);
    }
}
