using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using System.IO.Compression;
using System.Text.Json;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class BackupServiceCoreTests
{
    [Fact]
    public async Task CreateBackup_WhenInjectedSizeLimitIsExceededKeepsExistingBackupFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-create-limit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var backupPath = Path.Combine(directory, "existing.zip");
        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await File.WriteAllTextAsync(backupPath, "existing-backup-marker");

            var limited = new BackupService(new BackupArchiveLimits(1024 * 1024, 4, 1024, 1, 0));
            await Assert.ThrowsAsync<InvalidDataException>(() => limited.CreateBackupAsync(sourcePath, backupPath));

            Assert.Equal("existing-backup-marker", await File.ReadAllTextAsync(backupPath));
            Assert.Empty(Directory.EnumerateFiles(directory, "existing.zip.*.tmp"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestoreBackup_CanceledBeforeSwapKeepsCurrentDatabaseAndCleansTemporaryFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-cancel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await new BackupService().CreateBackupAsync(sourcePath, backupPath);
            var target = new CalendarRepository(targetPath);
            await target.InitializeAsync();
            await target.SaveSettingsAsync(new AppSettings { StartupTabIndex = 5 });
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new BackupService().RestoreBackupAsync(backupPath, targetPath, cancellation.Token));

            Assert.Equal(5, (await target.LoadSettingsAsync()).StartupTabIndex);
            Assert.Empty(Directory.EnumerateFiles(directory, "target.db.restore-*.tmp"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestoreBackup_RejectsArchiveOverInjectedLimitBeforeTouchingLiveDatabase()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-limit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await new BackupService().CreateBackupAsync(sourcePath, backupPath);
            var target = new CalendarRepository(targetPath);
            await target.InitializeAsync();
            await target.SaveSettingsAsync(new AppSettings { StartupTabIndex = 6 });

            var limited = new BackupService(new BackupArchiveLimits(1, 4, 1024, 1024, 0));
            await Assert.ThrowsAsync<InvalidDataException>(() => limited.RestoreBackupAsync(backupPath, targetPath));

            Assert.Equal(6, (await target.LoadSettingsAsync()).StartupTabIndex);
            Assert.Empty(Directory.EnumerateFiles(directory, "target.db.restore-*.tmp"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestoreBackup_RejectsDuplicateRequiredZipEntryBeforeTouchingLiveDatabase()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-duplicate-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var validPath = Path.Combine(directory, "valid.zip");
        var duplicatePath = Path.Combine(directory, "duplicate.zip");
        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await new BackupService().CreateBackupAsync(sourcePath, validPath);
            using (var input = ZipFile.OpenRead(validPath))
            using (var output = ZipFile.Open(duplicatePath, ZipArchiveMode.Create))
            {
                foreach (var entry in input.Entries)
                {
                    var copy = output.CreateEntry(entry.FullName);
                    using (var from = entry.Open())
                    using (var to = copy.Open())
                    {
                        from.CopyTo(to);
                    }
                    if (entry.FullName == BackupService.ManifestEntryName)
                    {
                        var duplicate = output.CreateEntry(entry.FullName);
                        using var duplicateStream = duplicate.Open();
                        duplicateStream.Write("{}"u8);
                    }
                }
            }
            var target = new CalendarRepository(targetPath);
            await target.InitializeAsync();
            await target.SaveSettingsAsync(new AppSettings { StartupTabIndex = 3 });

            await Assert.ThrowsAsync<InvalidDataException>(() => new BackupService().RestoreBackupAsync(duplicatePath, targetPath));

            Assert.Equal(3, (await target.LoadSettingsAsync()).StartupTabIndex);
            Assert.Empty(Directory.EnumerateFiles(directory, "target.db.restore-*.tmp"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestoreBackup_PreservesMatchingDeliveredReminderLedgerFromCurrentDatabase()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-reminder-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "calendar.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        try
        {
            var repository = new CalendarRepository(databasePath);
            await repository.InitializeAsync();
            var start = new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero);
            await repository.SaveEventAsync(new CalendarEvent
            {
                Id = "reminder-event", CalendarId = "primary", Title = "Synthetic reminder",
                Start = start, End = start.AddHours(1)
            });
            await new BackupService().CreateBackupAsync(databasePath, backupPath);

            var savedEvent = Assert.Single(await repository.LoadEventsAsync(start.AddDays(-1), start.AddDays(1)));
            var occurrenceKey = "synthetic-reminder-occurrence";
            var attempt = new ReminderDeliveryAttempt(
                occurrenceKey, savedEvent.Id, savedEvent.Id, savedEvent.UpdatedAt.UtcTicks,
                savedEvent.Title, "2026/11/03", start.AddMinutes(-5), start, start, 5,
                savedEvent.CalendarId, false, ReminderDeliveryAttemptState.Delivered, 1,
                DateTimeOffset.UtcNow, null);
            await repository.SaveSettingValueAsync("reminder:attempts", JsonSerializer.Serialize(new Dictionary<string, ReminderDeliveryAttempt>
            {
                [occurrenceKey] = attempt
            }));
            await repository.SaveSettingValueAsync("reminder:fired", JsonSerializer.Serialize(new Dictionary<string, string>
            {
                [occurrenceKey] = DateTimeOffset.UtcNow.ToString("O")
            }));

            await new BackupService().RestoreBackupAsync(backupPath, databasePath);

            var restoredAttempts = JsonSerializer.Deserialize<Dictionary<string, ReminderDeliveryAttempt>>(
                (await repository.LoadSettingValueAsync("reminder:attempts"))!);
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, restoredAttempts![occurrenceKey].State);
            Assert.Contains(occurrenceKey, JsonSerializer.Deserialize<Dictionary<string, string>>(
                (await repository.LoadSettingValueAsync("reminder:fired"))!)!.Keys);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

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

    [Fact]
    public async Task RestoreBackup_ReadyCreateRequiresRemoteReconciliationAndInvalidatesSyncBaseline()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-reconcile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await source.SaveSettingsAsync(new AppSettings
            {
                GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding("binding-A", "primary-remote", DateTimeOffset.UtcNow)
            });
            await source.SaveSyncTokenAsync("work", "stale-token");
            var local = new CalendarEvent
            {
                Id = "restore-create", CalendarId = "work", Title = "Restore create",
                Start = new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero),
                End = new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero)
            };
            var pending = SyncCreateOperation.CreatePending(local, "{\"Summary\":\"Restore create\"}");
            await source.SaveNewEventWithCreateOperationAsync(local, pending);
            var stored = Assert.Single(await source.LoadSyncCreateOperationsAsync(local.Id));
            var ready = stored with
            {
                AccountBindingId = "binding-A", CalendarId = "work", RemoteEventId = stored.OperationId,
                State = SyncCreateOperationState.Ready, PayloadJson = "{\"Id\":\"" + stored.OperationId + "\"}"
            };
            Assert.True(await source.TryPrepareSyncCreateOperationAsync(ready, stored.UpdatedAtUtcTicks, stored.LocalRevisionUtcTicks));
            await source.SaveSyncEventSnapshotAsync(new SyncEventSnapshot(local.Id, "binding-A", "work", stored.OperationId,
                "stale-etag", 2, "{\"Summary\":\"old snapshot\"}", DateTimeOffset.UtcNow.UtcTicks));
            var unbound = new CalendarEvent
            {
                Id = "restore-unbound", CalendarId = "work", Title = "Unbound restore create",
                Start = local.Start.AddDays(1), End = local.Start.AddDays(1).AddHours(1)
            };
            await source.SaveNewEventWithCreateOperationAsync(unbound,
                SyncCreateOperation.CreatePending(unbound, "{\"Summary\":\"unbound\"}"));
            var cancelled = new CalendarEvent
            {
                Id = "restore-cancelled", CalendarId = "work", Title = "Cancelled before request",
                Start = local.Start.AddDays(2), End = local.Start.AddDays(2).AddHours(1)
            };
            await source.SaveNewEventWithCreateOperationAsync(cancelled,
                SyncCreateOperation.CreatePending(cancelled, "{\"Summary\":\"cancelled\"}"));
            var pendingCancelled = Assert.Single(await source.LoadSyncCreateOperationsAsync(cancelled.Id));
            Assert.True(await source.TryUpdateSyncCreateOperationAsync(pendingCancelled with
            {
                State = SyncCreateOperationState.Held,
                ReasonCode = "CancelledBeforeRequest",
                Diagnostic = "Cancelled before any Google request because the local event was deleted."
            }, pendingCancelled.UpdatedAtUtcTicks));
            await new BackupService().CreateBackupAsync(sourcePath, backupPath);

            var service = new BackupService();
            await service.RestoreBackupAsync(backupPath, targetPath);
            var restored = new CalendarRepository(targetPath);
            await restored.InitializeAsync();

            var restoredOperation = Assert.Single(await restored.LoadSyncCreateOperationsAsync(local.Id));
            Assert.Equal(SyncCreateOperationState.OutcomeUnknown, restoredOperation.State);
            Assert.Equal("binding-A", restoredOperation.AccountBindingId);
            Assert.Equal(stored.OperationId, restoredOperation.RemoteEventId);
            Assert.Null(await restored.GetSyncTokenAsync("work"));
            Assert.True((await restored.LoadSettingsAsync()).GoogleCalendarSyncBinding!.RequiresConfirmation);
            Assert.Equal(1, (await restored.FindSyncEventSnapshotAsync(local.Id, "binding-A", "work", stored.OperationId))!.SchemaVersion);
            var heldUnbound = Assert.Single(await restored.LoadSyncCreateOperationsAsync(unbound.Id));
            Assert.Equal(SyncCreateOperationState.Held, heldUnbound.State);
            Assert.Null(heldUnbound.AccountBindingId);
            var restoredCancelled = Assert.Single(await restored.LoadSyncCreateOperationsAsync(cancelled.Id));
            Assert.Equal(SyncCreateOperationState.Held, restoredCancelled.State);
            Assert.Equal("CancelledBeforeRequest", restoredCancelled.ReasonCode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
