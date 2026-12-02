using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.App.Services;

public sealed class BackupService
{
    private const string ApplicationName = "FavGCalSchedulerClone";
    private static readonly string[] RequiredTables = ["events", "settings", "tags"];
    public const string DatabaseEntryName = "calendar.db";
    public const string ManifestEntryName = "manifest.json";
    public const int FormatVersion = 1;

    public async Task<BackupResult> CreateBackupAsync(string databasePath, string backupZipPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("Database path is required.", nameof(databasePath));
        }

        if (!File.Exists(databasePath))
        {
            throw new FileNotFoundException("Backup source database was not found.", databasePath);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(backupZipPath))!);
        var tempZipPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(backupZipPath))!, $"{Path.GetFileName(backupZipPath)}.{Guid.NewGuid():N}.tmp");
        var tempDatabasePath = Path.Combine(Path.GetTempPath(), $"{Path.GetFileName(databasePath)}.backup-{Guid.NewGuid():N}.tmp");

        try
        {
            await CreateConsistentDatabaseCopyAsync(databasePath, tempDatabasePath, cancellationToken);

            await using (var fileStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create))
            {
                var dbEntry = archive.CreateEntry(DatabaseEntryName, CompressionLevel.Optimal);
                await using (var source = new FileStream(tempDatabasePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                await using (var destination = dbEntry.Open())
                {
                    await source.CopyToAsync(destination, cancellationToken);
                }

                var manifest = new BackupManifest(
                    ApplicationName,
                    FormatVersion,
                    DateTimeOffset.Now,
                    Path.GetFileName(databasePath));
                var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                await using var manifestStream = manifestEntry.Open();
                await JsonSerializer.SerializeAsync(manifestStream, manifest, cancellationToken: cancellationToken);
            }

            File.Move(tempZipPath, backupZipPath, true);
            return new BackupResult(backupZipPath);
        }
        catch
        {
            if (File.Exists(tempZipPath))
            {
                File.Delete(tempZipPath);
            }

            throw;
        }
        finally
        {
            if (File.Exists(tempDatabasePath))
            {
                File.Delete(tempDatabasePath);
            }
        }
    }

    public async Task<RestoreResult> RestoreBackupAsync(string backupZipPath, string databasePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(backupZipPath))
        {
            throw new FileNotFoundException("Backup ZIP was not found.", backupZipPath);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        var backupDirectory = Path.GetDirectoryName(Path.GetFullPath(databasePath))!;
        var rollbackPath = Path.Combine(backupDirectory, $"{Path.GetFileName(databasePath)}.restore-backup-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        var tempRestorePath = Path.Combine(backupDirectory, $"{Path.GetFileName(databasePath)}.restore-{Guid.NewGuid():N}.tmp");
        var preparedRestorePath = Path.Combine(backupDirectory, $"{Path.GetFileName(databasePath)}.restore-prepared-{Guid.NewGuid():N}.tmp");
        var databaseWalPath = databasePath + "-wal";
        var databaseShmPath = databasePath + "-shm";
        var rollbackWalPath = rollbackPath + "-wal";
        var rollbackShmPath = rollbackPath + "-shm";
        var currentMoved = false;
        var walMoved = false;
        var shmMoved = false;

        try
        {
            using (var archive = ZipFile.OpenRead(backupZipPath))
            {
                ValidateArchive(archive);
                var dbEntry = archive.GetEntry(DatabaseEntryName)!;
                await using var source = dbEntry.Open();
                await using var destination = new FileStream(tempRestorePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await source.CopyToAsync(destination, cancellationToken);
            }

            await ValidateRestoredDatabaseAsync(tempRestorePath, cancellationToken);
            await PrepareRestoredDatabaseAsync(tempRestorePath, preparedRestorePath, cancellationToken);
            SqliteConnection.ClearAllPools();

            if (File.Exists(databasePath))
            {
                await MoveFileWithRetryAsync(databasePath, rollbackPath, overwrite: false, cancellationToken);
                currentMoved = true;
            }

            if (File.Exists(databaseWalPath))
            {
                await MoveFileWithRetryAsync(databaseWalPath, rollbackWalPath, overwrite: false, cancellationToken);
                walMoved = true;
            }

            if (File.Exists(databaseShmPath))
            {
                await MoveFileWithRetryAsync(databaseShmPath, rollbackShmPath, overwrite: false, cancellationToken);
                shmMoved = true;
            }

            await MoveFileWithRetryAsync(preparedRestorePath, databasePath, overwrite: true, cancellationToken);
            return new RestoreResult(databasePath, currentMoved ? rollbackPath : null);
        }
        catch
        {
            SqliteConnection.ClearAllPools();

            // Once the current database has been displaced, rollback is recovery work and
            // must not be aborted just because the caller's cancellation token was canceled.
            if (currentMoved && !File.Exists(databasePath) && File.Exists(rollbackPath))
            {
                await MoveFileWithRetryAsync(rollbackPath, databasePath, overwrite: false, CancellationToken.None);
            }

            if (walMoved && !File.Exists(databaseWalPath) && File.Exists(rollbackWalPath))
            {
                await MoveFileWithRetryAsync(rollbackWalPath, databaseWalPath, overwrite: false, CancellationToken.None);
            }

            if (shmMoved && !File.Exists(databaseShmPath) && File.Exists(rollbackShmPath))
            {
                await MoveFileWithRetryAsync(rollbackShmPath, databaseShmPath, overwrite: false, CancellationToken.None);
            }

            throw;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDeleteSqliteFiles(tempRestorePath);
            TryDeleteSqliteFiles(preparedRestorePath);
        }
    }

    private static void ValidateArchive(ZipArchive archive)
    {
        var manifestEntry = archive.GetEntry(ManifestEntryName);
        var dbEntry = archive.GetEntry(DatabaseEntryName);
        if (manifestEntry is null || dbEntry is null)
        {
            throw new InvalidDataException("The selected file is not a FavGCalSchedulerClone backup.");
        }

        BackupManifest? manifest;
        try
        {
            using var manifestStream = manifestEntry.Open();
            manifest = JsonSerializer.Deserialize<BackupManifest>(manifestStream);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The backup manifest is invalid.", ex);
        }

        if (manifest is null
            || !string.Equals(manifest.ApplicationName, ApplicationName, StringComparison.Ordinal)
            || manifest.FormatVersion != FormatVersion)
        {
            throw new InvalidDataException("The backup format is not supported.");
        }

        if (dbEntry.Length <= 0)
        {
            throw new InvalidDataException("The backup database is empty.");
        }
    }

    private static async Task ValidateRestoredDatabaseAsync(string databasePath, CancellationToken cancellationToken)
    {
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly
            };
            await using var connection = new SqliteConnection(builder.ToString());
            await connection.OpenAsync(cancellationToken);

            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA integrity_check;";
                var result = await command.ExecuteScalarAsync(cancellationToken) as string;
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("The backup database failed SQLite integrity_check.");
                }
            }

            foreach (var table in RequiredTables)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
                command.Parameters.AddWithValue("$name", table);
                var count = (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
                if (count == 0)
                {
                    throw new InvalidDataException($"The backup database is missing required table '{table}'.");
                }
            }
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (SqliteException ex)
        {
            throw new InvalidDataException("The backup database is not a valid SQLite database.", ex);
        }
    }

    private static async Task PrepareRestoredDatabaseAsync(
        string extractedDatabasePath,
        string preparedDatabasePath,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var migrationRepository = new CalendarRepository(extractedDatabasePath);
            await migrationRepository.InitializeAsync();
            await PrepareRestoredSyncStateAsync(extractedDatabasePath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // Re-copy through SQLite after migration so any WAL-backed schema/data changes
            // are consolidated into a standalone database file before the live swap.
            await CreateConsistentDatabaseCopyAsync(extractedDatabasePath, preparedDatabasePath, cancellationToken);
            await ValidateRestoredDatabaseAsync(preparedDatabasePath, cancellationToken);
        }
        catch (SqliteException ex)
        {
            throw new InvalidDataException("The backup database schema could not be migrated.", ex);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private static async Task PrepareRestoredSyncStateAsync(string databasePath, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(CreateConnectionString(databasePath));
        await connection.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using (var operations = connection.CreateCommand())
            {
                operations.Transaction = transaction;
                operations.CommandText = """
                    UPDATE sync_create_operations
                    SET state = CASE
                        WHEN state = 'Confirmed' THEN state
                        WHEN state = 'Orphaned' THEN state
                        WHEN reason_code = 'CancelledBeforeRequest' THEN 'Held'
                        WHEN account_binding_id IS NOT NULL AND calendar_id IS NOT NULL AND remote_event_id IS NOT NULL
                            THEN 'OutcomeUnknown'
                        ELSE 'Held'
                    END,
                    reason_code = CASE
                        WHEN reason_code = 'CancelledBeforeRequest' THEN reason_code
                        ELSE 'RestoreRequiresReconciliation'
                    END,
                    diagnostic = CASE
                        WHEN state IN ('Confirmed', 'Orphaned') OR reason_code = 'CancelledBeforeRequest' THEN diagnostic
                        ELSE 'バックアップ復元後の同期結果照合が必要です。同じアカウント・安定ID・markerを確認するまで再送しません。' ||
                            CASE WHEN diagnostic IS NULL OR diagnostic = '' THEN '' ELSE ' 以前の診断: ' || diagnostic END
                    END,
                    updated_at_utc_ticks = updated_at_utc_ticks + 1
                    WHERE state NOT IN ('Confirmed', 'Orphaned')
                    """;
                await operations.ExecuteNonQueryAsync(cancellationToken);
            }

            // Existing v1 snapshots were recorded from local create payloads, not a verified
            // Google response. Force the next full pull and keep these baselines untrusted.
            await using (var snapshots = connection.CreateCommand())
            {
                snapshots.Transaction = transaction;
                snapshots.CommandText = "UPDATE sync_event_snapshots SET snapshot_schema_version = 1; DELETE FROM settings WHERE key LIKE 'sync:%' OR key LIKE 'sync-recovery-start:%';";
                await snapshots.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var settings = connection.CreateCommand())
            {
                settings.Transaction = transaction;
                settings.CommandText = "SELECT value FROM settings WHERE key = 'app'";
                var json = await settings.ExecuteScalarAsync(cancellationToken) as string;
                if (!string.IsNullOrWhiteSpace(json))
                {
                    var appSettings = JsonSerializer.Deserialize<FavGCalSchedulerClone.App.Models.AppSettings>(json);
                    if (appSettings?.GoogleCalendarSyncBinding is { } binding)
                    {
                        appSettings.GoogleCalendarSyncBinding = binding with { RequiresConfirmation = true };
                        settings.CommandText = "UPDATE settings SET value = $value WHERE key = 'app'";
                        settings.Parameters.AddWithValue("$value", JsonSerializer.Serialize(appSettings));
                        await settings.ExecuteNonQueryAsync(cancellationToken);
                    }
                }
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private static async Task MoveFileWithRetryAsync(string sourcePath, string destinationPath, bool overwrite, CancellationToken cancellationToken)
    {
        const int maxAttempts = 5;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                SqliteConnection.ClearAllPools();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                File.Move(sourcePath, destinationPath, overwrite);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && IsTransientFileMoveFailure(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), cancellationToken);
            }
        }
    }

    private static bool IsTransientFileMoveFailure(Exception ex)
    {
        return ex is IOException or UnauthorizedAccessException;
    }

    private static async Task CreateConsistentDatabaseCopyAsync(string databasePath, string destinationPath, CancellationToken cancellationToken)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            await using var source = new SqliteConnection(CreateConnectionString(databasePath));
            await source.OpenAsync(cancellationToken);
            await using var destination = new SqliteConnection(CreateConnectionString(destinationPath));
            await destination.OpenAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            source.BackupDatabase(destination);
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private static string CreateConnectionString(string databasePath)
    {
        return new SqliteConnectionStringBuilder
        {
            DataSource = databasePath
        }.ToString();
    }

    private static void TryDeleteSqliteFiles(string databasePath)
    {
        foreach (var path in new[] { databasePath, databasePath + "-wal", databasePath + "-shm" })
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Temporary restore artifacts are best-effort cleanup only.
            }
        }
    }
}

public sealed record BackupManifest(string ApplicationName, int FormatVersion, DateTimeOffset CreatedAt, string SourceDatabaseFileName);
public sealed record BackupResult(string BackupPath);
public sealed record RestoreResult(string DatabasePath, string? PreviousDatabaseBackupPath);
