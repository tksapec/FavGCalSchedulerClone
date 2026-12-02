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
    public async Task RestoreBackup_WhenPreparedDatabaseSwapFails_RestoresDatabaseWalAndShmFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-swap-fault-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        var walMarker = new byte[] { 1, 3, 5, 7 };
        var shmMarker = new byte[] { 2, 4, 6, 8 };
        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await source.SaveSettingsAsync(new AppSettings { StartupTabIndex = 23 });
            await new BackupService().CreateBackupAsync(sourcePath, backupPath);

            var target = new CalendarRepository(targetPath);
            await target.InitializeAsync();
            await target.SaveSettingsAsync(new AppSettings { StartupTabIndex = 17 });
            SqliteConnection.ClearAllPools();

            var service = new BackupService(fileOperations: new FailPreparedDatabaseMove(targetPath, walMarker, shmMarker));
            await Assert.ThrowsAsync<IOException>(() => service.RestoreBackupAsync(backupPath, targetPath));

            Assert.True(File.Exists(targetPath));
            Assert.Equal(walMarker, await File.ReadAllBytesAsync(targetPath + "-wal"));
            Assert.Equal(shmMarker, await File.ReadAllBytesAsync(targetPath + "-shm"));
            File.Delete(targetPath + "-wal");
            File.Delete(targetPath + "-shm");
            Assert.Equal(17, (await target.LoadSettingsAsync()).StartupTabIndex);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestoreBackup_WhenDatabaseRollbackMoveFails_PreservesRecoveryDatabaseAndRestoresSidecars()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-rollback-fault-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        var walMarker = new byte[] { 10, 20, 30 };
        var shmMarker = new byte[] { 40, 50, 60 };
        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await new BackupService().CreateBackupAsync(sourcePath, backupPath);
            var target = new CalendarRepository(targetPath);
            await target.InitializeAsync();
            await target.SaveSettingsAsync(new AppSettings { StartupTabIndex = 19 });
            SqliteConnection.ClearAllPools();

            var exception = await Assert.ThrowsAsync<BackupRestoreRecoveryException>(() =>
                new BackupService(fileOperations: new FailPreparedAndDatabaseRollback(targetPath, walMarker, shmMarker))
                    .RestoreBackupAsync(backupPath, targetPath));

            Assert.False(File.Exists(targetPath));
            Assert.Equal(walMarker, await File.ReadAllBytesAsync(targetPath + "-wal"));
            Assert.Equal(shmMarker, await File.ReadAllBytesAsync(targetPath + "-shm"));
            var recoveryDatabase = Assert.Single(exception.RecoveryFiles, path =>
                path.Contains("restore-backup-", StringComparison.Ordinal)
                && !path.EndsWith("-wal", StringComparison.Ordinal)
                && !path.EndsWith("-shm", StringComparison.Ordinal));
            Assert.True(File.Exists(recoveryDatabase));
            Assert.Contains("target.db", recoveryDatabase, StringComparison.Ordinal);
            Assert.Single(exception.RollbackFailures);
            var recoveryMarker = targetPath + ".restore-recovery.json";
            Assert.True(File.Exists(recoveryMarker));

            var restartedRepository = new CalendarRepository(targetPath);
            await Assert.ThrowsAsync<DatabaseRestoreRecoveryPendingException>(() => restartedRepository.InitializeAsync());
            await Assert.ThrowsAsync<DatabaseRestoreRecoveryPendingException>(
                () => restartedRepository.LoadSettingValueAsync("startup-tab-index"));
            Assert.False(File.Exists(targetPath));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RepositoryInitialization_WhenRestoreRecoveryMarkerIsCorruptFailsClosedBeforeCreatingDatabase()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-corrupt-recovery-marker-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "calendar.db");
        try
        {
            await File.WriteAllTextAsync(databasePath + ".restore-recovery.json", "{not-json");

            var exception = await Assert.ThrowsAsync<DatabaseRestoreRecoveryPendingException>(() => new CalendarRepository(databasePath).InitializeAsync());

            Assert.Contains("復旧", exception.Message);
            Assert.False(File.Exists(databasePath));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RepositoryInitialization_WhenRestoreRecoveryMarkerPathIsDirectoryFailsClosedBeforeCreatingDatabase()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-recovery-marker-directory-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "calendar.db");
        var markerPath = databasePath + ".restore-recovery.json";
        try
        {
            Directory.CreateDirectory(markerPath);

            var exception = await Assert.ThrowsAsync<DatabaseRestoreRecoveryPendingException>(
                () => new CalendarRepository(databasePath).InitializeAsync());

            Assert.Contains(markerPath, exception.RecoveryPaths);
            Assert.False(File.Exists(databasePath));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestoreBackup_WhenFirstDatabaseRestoreSwapFailsKeepsMarkerAndPreventsEmptyDatabaseCreation()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-first-restore-fault-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await source.SaveSettingsAsync(new AppSettings { StartupTabIndex = 12 });
            await new BackupService().CreateBackupAsync(sourcePath, backupPath);

            await Assert.ThrowsAsync<BackupRestoreRecoveryException>(() =>
                new BackupService(fileOperations: new FailPreparedSwap())
                    .RestoreBackupAsync(backupPath, targetPath));

            Assert.False(File.Exists(targetPath));
            Assert.True(File.Exists(targetPath + ".restore-recovery.json"));
            await Assert.ThrowsAsync<DatabaseRestoreRecoveryPendingException>(
                () => new CalendarRepository(targetPath).InitializeAsync());
            Assert.False(File.Exists(targetPath));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("-wal")]
    [InlineData("-shm")]
    public async Task RestoreBackup_WhenMovingSidecarAsideFails_RestoresOriginalDatabaseGeneration(string failedSuffix)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-sidecar-fault-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        var walMarker = new byte[] { 71, 72, 73 };
        var shmMarker = new byte[] { 81, 82, 83 };
        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await new BackupService().CreateBackupAsync(sourcePath, backupPath);
            var target = new CalendarRepository(targetPath);
            await target.InitializeAsync();
            await target.SaveSettingsAsync(new AppSettings { StartupTabIndex = 29 });
            SqliteConnection.ClearAllPools();

            await Assert.ThrowsAsync<IOException>(() => new BackupService(
                fileOperations: new FailSidecarMove(targetPath, failedSuffix, walMarker, shmMarker))
                .RestoreBackupAsync(backupPath, targetPath));

            Assert.True(File.Exists(targetPath));
            Assert.Equal(walMarker, await File.ReadAllBytesAsync(targetPath + "-wal"));
            Assert.Equal(shmMarker, await File.ReadAllBytesAsync(targetPath + "-shm"));
            File.Delete(targetPath + "-wal");
            File.Delete(targetPath + "-shm");
            Assert.Equal(29, (await target.LoadSettingsAsync()).StartupTabIndex);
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
    public async Task RestoreBackup_PreservesNewerExplicitSnoozeAfterOlderDeliveredAttempt()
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
            var savedEvent = Assert.Single(await repository.LoadEventsAsync(start.AddDays(-1), start.AddDays(1)));
            var occurrenceKey = "synthetic-reminder-occurrence";
            var deliveredAt = DateTimeOffset.UtcNow.AddMinutes(-20);
            var attempt = new ReminderDeliveryAttempt(
                occurrenceKey, savedEvent.Id, savedEvent.Id, savedEvent.UpdatedAt.UtcTicks,
                savedEvent.Title, "2026/11/03", start.AddMinutes(-5), start, start, 5,
                savedEvent.CalendarId, false, ReminderDeliveryAttemptState.Delivered, 1,
                deliveredAt, null);
            await repository.SaveSettingValueAsync("reminder:attempts", JsonSerializer.Serialize(new Dictionary<string, ReminderDeliveryAttempt>
            {
                [occurrenceKey] = attempt
            }));
            await repository.SaveSettingValueAsync("reminder:fired", JsonSerializer.Serialize(new Dictionary<string, string>
            {
                [occurrenceKey] = deliveredAt.ToString("O")
            }));
            await new BackupService().CreateBackupAsync(databasePath, backupPath);

            var snoozeAt = deliveredAt.AddMinutes(5);
            var snoozeUntil = snoozeAt.AddMinutes(30);
            await repository.SaveSettingValueAsync("reminder:attempts", JsonSerializer.Serialize(new Dictionary<string, ReminderDeliveryAttempt>
            {
                [occurrenceKey] = attempt with { State = ReminderDeliveryAttemptState.RetryScheduled, UpdatedAt = snoozeAt }
            }));
            await repository.SaveSettingValueAsync("reminder:snoozed", JsonSerializer.Serialize(new Dictionary<string, string>
            {
                [occurrenceKey] = snoozeUntil.ToString("O")
            }));

            await new BackupService().RestoreBackupAsync(backupPath, databasePath);

            var restoredAttempts = JsonSerializer.Deserialize<Dictionary<string, ReminderDeliveryAttempt>>(
                (await repository.LoadSettingValueAsync("reminder:attempts"))!);
            Assert.Equal(ReminderDeliveryAttemptState.RetryScheduled, restoredAttempts![occurrenceKey].State);
            Assert.Equal(snoozeUntil.ToString("O"), JsonSerializer.Deserialize<Dictionary<string, string>>(
                (await repository.LoadSettingValueAsync("reminder:snoozed"))!)![occurrenceKey]);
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
    public async Task RestoreBackup_DoesNotMergeReminderStateFromDifferentEventRevision()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"backup-reminder-revision-{Guid.NewGuid():N}");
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
                Id = "revision-event", CalendarId = "primary", Title = "Backup revision", Start = start, End = start.AddHours(1)
            });
            var backedUpEvent = Assert.Single(await repository.LoadEventsAsync(start.AddDays(-1), start.AddDays(1)));
            const string occurrenceKey = "revision-occurrence";
            var deliveredAt = DateTimeOffset.UtcNow.AddMinutes(-20);
            var backedUpAttempt = CreateAttempt(backedUpEvent, occurrenceKey, deliveredAt, ReminderDeliveryAttemptState.Delivered);
            await repository.SaveSettingValueAsync("reminder:attempts", JsonSerializer.Serialize(new Dictionary<string, ReminderDeliveryAttempt>
            {
                [occurrenceKey] = backedUpAttempt
            }));
            await new BackupService().CreateBackupAsync(databasePath, backupPath);

            await repository.SaveEventAsync(new CalendarEvent
            {
                Id = backedUpEvent.Id, CalendarId = backedUpEvent.CalendarId, Title = "Live newer revision",
                Start = backedUpEvent.Start, End = backedUpEvent.End
            });
            var currentEvent = Assert.Single(await repository.LoadEventsAsync(start.AddDays(-1), start.AddDays(1)));
            var currentAttempt = CreateAttempt(currentEvent, occurrenceKey, deliveredAt.AddMinutes(5), ReminderDeliveryAttemptState.RetryScheduled);
            await repository.SaveSettingValueAsync("reminder:attempts", JsonSerializer.Serialize(new Dictionary<string, ReminderDeliveryAttempt>
            {
                [occurrenceKey] = currentAttempt
            }));
            var retryAt = currentAttempt.UpdatedAt.AddMinutes(30);
            await repository.SaveSettingValueAsync("reminder:snoozed", JsonSerializer.Serialize(new Dictionary<string, string>
            {
                [occurrenceKey] = retryAt.ToString("O")
            }));

            await new BackupService().RestoreBackupAsync(backupPath, databasePath);

            var restoredAttempts = JsonSerializer.Deserialize<Dictionary<string, ReminderDeliveryAttempt>>(
                (await repository.LoadSettingValueAsync("reminder:attempts"))!);
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, restoredAttempts![occurrenceKey].State);
            Assert.Empty(JsonSerializer.Deserialize<Dictionary<string, string>>(
                (await repository.LoadSettingValueAsync("reminder:snoozed"))!)
                ?? throw new InvalidDataException("Restored snooze state is unavailable."));
            Assert.Equal("Backup revision", Assert.Single(await repository.LoadEventsAsync(start.AddDays(-1), start.AddDays(1))).Title);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }

        static ReminderDeliveryAttempt CreateAttempt(CalendarEvent calendarEvent, string key, DateTimeOffset updatedAt, ReminderDeliveryAttemptState state) =>
            new(key, calendarEvent.Id, calendarEvent.Id, calendarEvent.UpdatedAt.UtcTicks,
                calendarEvent.Title, "2026/11/03", updatedAt.AddMinutes(-5), calendarEvent.Start, calendarEvent.Start,
                5, calendarEvent.CalendarId, false, state, 1, updatedAt, null);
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
            Assert.False(File.Exists(targetPath + ".restore-recovery.json"));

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreBackup_ReadyOrInFlightCreateRequiresRemoteReconciliationAndInvalidatesSyncBaseline(bool inFlight)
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
            if (inFlight)
            {
                var prepared = Assert.Single(await source.LoadSyncCreateOperationsAsync(local.Id));
                Assert.True(await source.TryUpdateSyncCreateOperationAsync(
                    prepared with { State = SyncCreateOperationState.InFlight }, prepared.UpdatedAtUtcTicks));
            }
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

    private sealed class FailPreparedDatabaseMove : IBackupFileOperations
    {
        private readonly string _databasePath;
        private readonly byte[] _walMarker;
        private readonly byte[] _shmMarker;

        public FailPreparedDatabaseMove(string databasePath, byte[] walMarker, byte[] shmMarker)
        {
            _databasePath = databasePath;
            _walMarker = walMarker;
            _shmMarker = shmMarker;
        }

        public void BeforeSwap(string databasePath)
        {
            Assert.Equal(_databasePath, databasePath);
            File.WriteAllBytes(_databasePath + "-wal", _walMarker);
            File.WriteAllBytes(_databasePath + "-shm", _shmMarker);
        }

        public void Move(string sourcePath, string destinationPath, bool overwrite)
        {
            if (sourcePath.Contains("restore-prepared-", StringComparison.Ordinal))
            {
                throw new IOException("Synthetic prepared-database swap failure.");
            }

            File.Move(sourcePath, destinationPath, overwrite);
        }
    }

    private sealed class FailPreparedSwap : IBackupFileOperations
    {
        public void Move(string sourcePath, string destinationPath, bool overwrite)
        {
            if (sourcePath.Contains("restore-prepared-", StringComparison.Ordinal))
                throw new IOException("Synthetic prepared swap failure.");
            File.Move(sourcePath, destinationPath, overwrite);
        }
    }

    private sealed class FailPreparedAndDatabaseRollback : IBackupFileOperations
    {
        private readonly string _databasePath;
        private readonly byte[] _walMarker;
        private readonly byte[] _shmMarker;

        public FailPreparedAndDatabaseRollback(string databasePath, byte[] walMarker, byte[] shmMarker)
        {
            _databasePath = databasePath;
            _walMarker = walMarker;
            _shmMarker = shmMarker;
        }

        public void BeforeSwap(string databasePath)
        {
            Assert.Equal(_databasePath, databasePath);
            File.WriteAllBytes(_databasePath + "-wal", _walMarker);
            File.WriteAllBytes(_databasePath + "-shm", _shmMarker);
        }

        public void Move(string sourcePath, string destinationPath, bool overwrite)
        {
            if (sourcePath.Contains("restore-prepared-", StringComparison.Ordinal))
            {
                throw new IOException("Synthetic prepared swap failure.");
            }
            if (sourcePath.Contains("restore-backup-", StringComparison.Ordinal)
                && string.Equals(destinationPath, _databasePath, StringComparison.Ordinal))
            {
                throw new IOException("Synthetic database rollback failure.");
            }
            File.Move(sourcePath, destinationPath, overwrite);
        }
    }

    private sealed class FailSidecarMove(string databasePath, string failedSuffix, byte[] walMarker, byte[] shmMarker)
        : IBackupFileOperations
    {
        public void BeforeSwap(string currentDatabasePath)
        {
            Assert.Equal(databasePath, currentDatabasePath);
            File.WriteAllBytes(databasePath + "-wal", walMarker);
            File.WriteAllBytes(databasePath + "-shm", shmMarker);
        }

        public void Move(string sourcePath, string destinationPath, bool overwrite)
        {
            if (sourcePath == databasePath + failedSuffix)
            {
                throw new IOException("Synthetic sidecar move failure.");
            }
            File.Move(sourcePath, destinationPath, overwrite);
        }
    }
}
