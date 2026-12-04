using System.IO.Compression;
using System.Text.Json;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.App.Services;

public sealed class BackupService
{
    private const string ApplicationName = "FavGCalSchedulerClone";
    private static readonly string[] RequiredTables = ["events", "settings", "tags"];
    public const string DatabaseEntryName = "calendar.db";
    public const string ManifestEntryName = "manifest.json";
    public const int FormatVersion = 1;
    private readonly BackupArchiveLimits _limits;
    private readonly IBackupFileOperations _fileOperations;

    public BackupService(BackupArchiveLimits? limits = null, IBackupFileOperations? fileOperations = null)
    {
        _limits = limits ?? BackupArchiveLimits.Default;
        _fileOperations = fileOperations ?? PhysicalBackupFileOperations.Instance;
    }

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
            using var sourceLease = DatabaseRestoreCoordination.EnterConnection(databasePath);
            await CreateConsistentDatabaseCopyAsync(databasePath, tempDatabasePath, cancellationToken);
            var databaseBytes = new FileInfo(tempDatabasePath).Length;
            if (databaseBytes > _limits.MaximumDatabaseBytes)
            {
                throw new InvalidDataException($"DBがバックアップ上限({_limits.MaximumDatabaseBytes} bytes)を超えています。既存の保存ファイルは変更していません。");
            }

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

            if (new FileInfo(tempZipPath).Length > _limits.MaximumArchiveBytes)
            {
                throw new InvalidDataException($"作成したZIPが上限({_limits.MaximumArchiveBytes} bytes)を超えています。既存の保存ファイルは変更していません。");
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

        var archiveFile = new FileInfo(backupZipPath);
        if (archiveFile.Length > _limits.MaximumArchiveBytes)
        {
            throw new InvalidDataException($"バックアップZIPが上限({_limits.MaximumArchiveBytes} bytes)を超えています。");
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
        var originalDatabaseExisted = false;
        var originalWalExisted = false;
        var originalShmExisted = false;
        var databaseMoved = false;
        var walMoved = false;
        var shmMoved = false;
        var restoreJournalCreated = false;
        var preserveRecoveryArtifacts = false;
        var newDatabaseInstalled = false;
        DatabaseRestoreExclusiveLease? restoreCoordinationLease = null;

        try
        {
            using (var archive = ZipFile.OpenRead(backupZipPath))
            {
                var (dbEntry, declaredDatabaseBytes) = await ValidateArchiveAsync(archive, _limits, cancellationToken);
                EnsureRestoreSpace(backupDirectory, declaredDatabaseBytes, _limits);
                await using var source = dbEntry.Open();
                await using var destination = new FileStream(tempRestorePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var copiedBytes = await CopyBoundedAsync(source, destination, _limits.MaximumDatabaseBytes, cancellationToken);
                if (copiedBytes != declaredDatabaseBytes)
                {
                    throw new InvalidDataException("バックアップDBの実データサイズがZIPの記録と一致しません。");
                }
            }

            await ValidateRestoredDatabaseAsync(tempRestorePath, cancellationToken);
            restoreCoordinationLease = await DatabaseRestoreCoordination.EnterRestoreAsync(databasePath, cancellationToken);
            await PrepareRestoredDatabaseAsync(tempRestorePath, preparedRestorePath, databasePath, cancellationToken);
            SqliteConnection.ClearAllPools();
            _fileOperations.BeforeSwap(databasePath);

            originalDatabaseExisted = File.Exists(databasePath);
            originalWalExisted = File.Exists(databaseWalPath);
            originalShmExisted = File.Exists(databaseShmPath);
            DatabaseRestoreRecoveryJournal.WritePending(databasePath,
                [databasePath, databaseWalPath, databaseShmPath, rollbackPath, rollbackWalPath, rollbackShmPath,
                 tempRestorePath, preparedRestorePath],
                originalDatabaseExisted, originalWalExisted, originalShmExisted);
            restoreJournalCreated = true;

            if (originalDatabaseExisted)
            {
                await MoveFileWithRetryAsync(databasePath, rollbackPath, overwrite: false, cancellationToken);
                databaseMoved = true;
            }

            if (originalWalExisted)
            {
                await MoveFileWithRetryAsync(databaseWalPath, rollbackWalPath, overwrite: false, cancellationToken);
                walMoved = true;
            }

            if (originalShmExisted)
            {
                await MoveFileWithRetryAsync(databaseShmPath, rollbackShmPath, overwrite: false, cancellationToken);
                shmMoved = true;
            }

            await MoveFileWithRetryAsync(preparedRestorePath, databasePath, overwrite: true, cancellationToken);
            newDatabaseInstalled = true;
            DatabaseRestoreRecoveryJournal.ClearPending(databasePath);
            restoreJournalCreated = false;
            return new RestoreResult(databasePath, originalDatabaseExisted ? rollbackPath : null);
        }
        catch (Exception restoreException)
        {
            if (!restoreJournalCreated)
            {
                // Validation and journal-creation failures happen before any live-file move.
                // In particular, never consume a marker left by a previous interrupted swap.
                throw;
            }

            SqliteConnection.ClearAllPools();
            var rollbackFailures = new List<Exception>();

            if (newDatabaseInstalled)
            {
                // The prepared generation is live but the durable marker could not be
                // cleared. Preserve both generations and require restart/manual recovery.
                rollbackFailures.Add(new IOException("復元DBは配置済みですが、復旧マーカーを解除できませんでした。"));
            }
            else
            {
                // Attempt every recovery move independently. A rollback path plus a live
                // path is ambiguous; preserve both and fail closed instead of overwriting.
                await TryRestoreFileAsync(originalDatabaseExisted, databaseMoved,
                    rollbackPath, databasePath, rollbackFailures);
                await TryRestoreFileAsync(originalWalExisted, walMoved,
                    rollbackWalPath, databaseWalPath, rollbackFailures);
                await TryRestoreFileAsync(originalShmExisted, shmMoved,
                    rollbackShmPath, databaseShmPath, rollbackFailures);

                if (!originalDatabaseExisted)
                {
                    // There is no prior database generation that can prove the live path
                    // is safe to initialize after a failed restore attempt.
                    rollbackFailures.Add(new IOException("復元開始前に稼働DBが存在せず、失敗後に新規DBを作成しないため復旧マーカーを保持します。"));
                }

                if (rollbackFailures.Count == 0)
                {
                    try
                    {
                        DatabaseRestoreRecoveryJournal.ClearPending(databasePath);
                        restoreJournalCreated = false;
                    }
                    catch (Exception exception)
                    {
                        rollbackFailures.Add(exception);
                    }
                }
            }

            if (rollbackFailures.Count > 0)
            {
                preserveRecoveryArtifacts = true;
                throw new BackupRestoreRecoveryException(
                    databasePath,
                    new[] { databasePath, databaseWalPath, databaseShmPath, rollbackPath, rollbackWalPath,
                        rollbackShmPath, tempRestorePath, preparedRestorePath, DatabaseRestoreRecoveryJournal.GetPath(databasePath) }
                        .Where(File.Exists).ToArray(),
                    restoreException,
                    rollbackFailures);
            }

            throw;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (!preserveRecoveryArtifacts)
            {
                TryDeleteSqliteFiles(tempRestorePath);
                TryDeleteSqliteFiles(preparedRestorePath);
            }

            restoreCoordinationLease?.Dispose();
        }
    }

    private async Task TryRestoreFileAsync(bool originallyExisted, bool moveCompleted,
        string rollbackPath, string livePath, List<Exception> failures)
    {
        var rollbackExists = File.Exists(rollbackPath);
        var liveExists = File.Exists(livePath);
        if (!rollbackExists)
        {
            if (moveCompleted || originallyExisted != liveExists)
                failures.Add(new IOException($"復元前のファイル世代を確認できません。live={livePath}"));
            return;
        }

        if (!originallyExisted)
        {
            failures.Add(new IOException($"復元前は存在しないファイルに復旧候補が現れたため保全しました。live={livePath}, recovery={rollbackPath}"));
            return;
        }

        if (!rollbackExists || liveExists)
        {
            failures.Add(new IOException($"復旧元とliveファイルの状態が曖昧なため上書きを停止しました。live={livePath}, recovery={rollbackPath}"));
            return;
        }

        try
        {
            await MoveFileWithRetryAsync(rollbackPath, livePath, overwrite: false, CancellationToken.None);
            if (!File.Exists(livePath) || File.Exists(rollbackPath))
                failures.Add(new IOException($"復旧ファイル移動後の世代を確認できません。live={livePath}, recovery={rollbackPath}"));
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    private static async Task<(ZipArchiveEntry DatabaseEntry, long DatabaseBytes)> ValidateArchiveAsync(
        ZipArchive archive,
        BackupArchiveLimits limits,
        CancellationToken cancellationToken)
    {
        if (archive.Entries.Count > limits.MaximumEntryCount)
        {
            throw new InvalidDataException("バックアップZIPのエントリ数が上限を超えています。");
        }

        var manifestEntries = archive.Entries.Where(entry => string.Equals(entry.FullName, ManifestEntryName, StringComparison.Ordinal)).ToArray();
        var dbEntries = archive.Entries.Where(entry => string.Equals(entry.FullName, DatabaseEntryName, StringComparison.Ordinal)).ToArray();
        if (manifestEntries.Length > 1 || dbEntries.Length > 1)
        {
            throw new InvalidDataException("バックアップZIPに重複した必須エントリがあります。");
        }
        var manifestEntry = manifestEntries.SingleOrDefault();
        var dbEntry = dbEntries.SingleOrDefault();
        if (manifestEntry is null || dbEntry is null)
        {
            throw new InvalidDataException("The selected file is not a FavGCalSchedulerClone backup.");
        }

        if (manifestEntry.Length > limits.MaximumManifestBytes || dbEntry.Length > limits.MaximumDatabaseBytes)
        {
            throw new InvalidDataException("バックアップ内のmanifestまたはDBがサイズ上限を超えています。");
        }

        BackupManifest? manifest;
        try
        {
            using var manifestStream = manifestEntry.Open();
            using var boundedManifest = new MemoryStream();
            var read = await CopyBoundedAsync(manifestStream, boundedManifest, limits.MaximumManifestBytes, cancellationToken);
            if (read != manifestEntry.Length)
            {
                throw new InvalidDataException("バックアップmanifestの実データサイズがZIPの記録と一致しません。");
            }
            boundedManifest.Position = 0;
            manifest = JsonSerializer.Deserialize<BackupManifest>(boundedManifest);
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

        return (dbEntry, dbEntry.Length);
    }

    private static async Task<long> CopyBoundedAsync(Stream source, Stream destination, long maximumBytes, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        long total = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0) return total;
            total = checked(total + read);
            if (total > maximumBytes) throw new InvalidDataException("バックアップの展開サイズが上限を超えています。");
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    private static void EnsureRestoreSpace(string directory, long databaseBytes, BackupArchiveLimits limits)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrEmpty(root)) throw new IOException("復元先のドライブを特定できません。");
            var available = new DriveInfo(root).AvailableFreeSpace;
            var required = checked(databaseBytes * 2 + limits.RestoreSpaceReserveBytes);
            if (available < required)
            {
                throw new IOException($"復元用の空き容量が不足しています。必要目安: {required} bytes、空き: {available} bytes。");
            }
        }
        catch (InvalidDataException) { throw; }
        catch (IOException) { throw; }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new IOException("復元先の空き容量を確認できません。復元を中止しました。", ex);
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
        string currentDatabasePath,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var migrationRepository = new CalendarRepository(extractedDatabasePath);
            await migrationRepository.InitializeAsync();
            await MergeRestoredReminderStateAsync(currentDatabasePath, extractedDatabasePath, cancellationToken);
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

    private static async Task MergeRestoredReminderStateAsync(string currentPath, string restoredPath, CancellationToken cancellationToken)
    {
        if (!File.Exists(currentPath)) return;
        SqliteConnection.ClearAllPools();
        await using var current = new SqliteConnection(CreateConnectionString(currentPath));
        await current.OpenAsync(cancellationToken);
        await using var target = new SqliteConnection(CreateConnectionString(restoredPath));
        await target.OpenAsync(cancellationToken);
        await using var transaction = target.BeginTransaction();
        try
        {
            var currentFired = await ReadJsonSettingAsync<Dictionary<string, string>>(current, null, "reminder:fired", cancellationToken)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
            var restoredFired = await ReadJsonSettingAsync<Dictionary<string, string>>(target, transaction, "reminder:fired", cancellationToken)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
            var currentSnoozed = await ReadJsonSettingAsync<Dictionary<string, string>>(current, null, "reminder:snoozed", cancellationToken)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
            var restoredSnoozed = await ReadJsonSettingAsync<Dictionary<string, string>>(target, transaction, "reminder:snoozed", cancellationToken)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
            ValidateReminderTimestampState(currentFired, "稼働DB fired");
            ValidateReminderTimestampState(restoredFired, "復元DB fired");
            ValidateReminderTimestampState(currentSnoozed, "稼働DB snoozed");
            ValidateReminderTimestampState(restoredSnoozed, "復元DB snoozed");
            var currentAttempts = await ReadJsonSettingAsync<Dictionary<string, ReminderDeliveryAttempt>>(current, null, "reminder:attempts", cancellationToken)
                ?? new Dictionary<string, ReminderDeliveryAttempt>(StringComparer.Ordinal);
            var restoredAttempts = await ReadJsonSettingAsync<Dictionary<string, ReminderDeliveryAttempt>>(target, transaction, "reminder:attempts", cancellationToken)
                ?? new Dictionary<string, ReminderDeliveryAttempt>(StringComparer.Ordinal);
            foreach (var (key, attempt) in restoredAttempts)
            {
                if (attempt is null || !string.Equals(key, attempt.OccurrenceKey, StringComparison.Ordinal)
                    || !Enum.IsDefined(attempt.State))
                {
                    throw new InvalidDataException("復元backupの通知送達台帳に不正な項目があります。復元前のDBは変更していません。");
                }
            }
            foreach (var (key, attempt) in currentAttempts)
            {
                ValidateReminderAttempt(key, attempt, "稼働DB");
                if (!await HasMatchingRestoredEventAsync(target, transaction, attempt, cancellationToken)) continue;
                if (!restoredAttempts.TryGetValue(key, out var restoredAttempt))
                {
                    restoredAttempts[key] = attempt;
                    MergeMatchingFiredState(key, attempt, currentFired, restoredFired);
                    MergeMatchingSnoozeState(key, attempt, currentSnoozed, restoredSnoozed);
                }
                else if (SameReminderIdentity(attempt, restoredAttempt))
                {
                    var selected = SelectReminderAttemptForRestore(
                        attempt, restoredAttempt,
                        currentSnoozed.GetValueOrDefault(key), restoredSnoozed.GetValueOrDefault(key));
                    restoredAttempts[key] = selected;
                    if (ReferenceEquals(selected, attempt))
                    {
                        MergeMatchingFiredState(key, attempt, currentFired, restoredFired);
                        MergeMatchingSnoozeState(key, attempt, currentSnoozed, restoredSnoozed);
                    }
                }
            }

            // Legacy fired/snooze keys have no calendar or revision identity. Do not copy them
            // across a restore unless a matching attempt above established that identity.
            foreach (var (key, attempt) in restoredAttempts)
            {
                ValidateReminderAttempt(key, attempt, "復元DB");
            }
            await WriteJsonSettingAsync(target, transaction, "reminder:fired", restoredFired, cancellationToken);
            await WriteJsonSettingAsync(target, transaction, "reminder:snoozed", restoredSnoozed, cancellationToken);
            await WriteJsonSettingAsync(target, transaction, "reminder:attempts", restoredAttempts, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private static async Task<T?> ReadJsonSettingAsync<T>(SqliteConnection connection, SqliteTransaction? transaction, string key, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        var json = await command.ExecuteScalarAsync(cancellationToken) as string;
        if (string.IsNullOrWhiteSpace(json)) return default;
        try
        {
            return JsonSerializer.Deserialize<T>(json)
                ?? throw new InvalidDataException($"通知状態 '{key}' がJSON nullです。復元前のDBは変更していません。");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"復元時に通知状態 '{key}' を読み取れません。復元前のDBは変更していません。", ex);
        }
    }

    private static async Task WriteJsonSettingAsync<T>(SqliteConnection connection, SqliteTransaction transaction, string key, T value, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO settings(key, value) VALUES($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(value));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> HasMatchingRestoredEventAsync(SqliteConnection connection, SqliteTransaction transaction, ReminderDeliveryAttempt attempt, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM events WHERE id = $id AND calendar_id = $calendar AND updated_at_utc_ticks = $revision";
        command.Parameters.AddWithValue("$id", attempt.SourceEventId);
        command.Parameters.AddWithValue("$calendar", attempt.CalendarId);
        command.Parameters.AddWithValue("$revision", attempt.SourceRevisionUtcTicks);
        return (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L) > 0;
    }

    private static bool SameReminderIdentity(ReminderDeliveryAttempt left, ReminderDeliveryAttempt right) =>
        string.Equals(left.OccurrenceKey, right.OccurrenceKey, StringComparison.Ordinal)
        && string.Equals(left.EventId, right.EventId, StringComparison.Ordinal)
        && string.Equals(left.SourceEventId, right.SourceEventId, StringComparison.Ordinal)
        && left.SourceRevisionUtcTicks == right.SourceRevisionUtcTicks
        && string.Equals(left.CalendarId, right.CalendarId, StringComparison.Ordinal)
        && left.IsTodoLike == right.IsTodoLike;

    private static ReminderDeliveryAttempt SelectReminderAttemptForRestore(
        ReminderDeliveryAttempt current,
        ReminderDeliveryAttempt restored,
        string? currentSnoozeValue,
        string? restoredSnoozeValue)
    {
        if (current.UpdatedAt > restored.UpdatedAt) return current;
        if (restored.UpdatedAt > current.UpdatedAt) return restored;

        var currentHasLaterExplicitSnooze = current.State == ReminderDeliveryAttemptState.RetryScheduled
            && DateTimeOffset.TryParse(currentSnoozeValue, out var currentUntil)
            && currentUntil > current.UpdatedAt;
        var restoredHasLaterExplicitSnooze = restored.State == ReminderDeliveryAttemptState.RetryScheduled
            && DateTimeOffset.TryParse(restoredSnoozeValue, out var restoredUntil)
            && restoredUntil > restored.UpdatedAt;
        if (currentHasLaterExplicitSnooze != restoredHasLaterExplicitSnooze)
        {
            return currentHasLaterExplicitSnooze ? current : restored;
        }

        // Equal or clock-skewed timestamps are ambiguous: retain the state that blocks
        // automatic delivery rather than inventing a newer user action.
        return ReminderStateSafetyRank(current.State) >= ReminderStateSafetyRank(restored.State)
            ? current
            : restored;
    }

    private static int ReminderStateSafetyRank(ReminderDeliveryAttemptState state) => state switch
    {
        ReminderDeliveryAttemptState.Delivered => 3,
        ReminderDeliveryAttemptState.OutcomeUnknown or ReminderDeliveryAttemptState.Failed or ReminderDeliveryAttemptState.InFlight => 2,
        ReminderDeliveryAttemptState.RetryScheduled => 1,
        _ => 0
    };

    private static void ValidateReminderAttempt(string key, ReminderDeliveryAttempt attempt, string source)
    {
        if (attempt is null || !string.Equals(key, attempt.OccurrenceKey, StringComparison.Ordinal)
            || !Enum.IsDefined(attempt.State))
        {
            throw new InvalidDataException($"{source}の通知送達台帳に不正な項目があります。復元前のDBは変更していません。");
        }
    }

    private static void ValidateReminderTimestampState(IReadOnlyDictionary<string, string> state, string source)
    {
        foreach (var (key, value) in state)
        {
            if (string.IsNullOrWhiteSpace(key) || !DateTimeOffset.TryParse(value, out _))
            {
                throw new InvalidDataException($"{source}に不正なkeyまたは日時があります。復元前のDBは変更していません。");
            }
        }
    }

    private static void MergeMatchingFiredState(
        string key,
        ReminderDeliveryAttempt attempt,
        IReadOnlyDictionary<string, string> currentFired,
        IDictionary<string, string> restoredFired)
    {
        if (attempt.State is not (ReminderDeliveryAttemptState.Delivered or ReminderDeliveryAttemptState.RetryScheduled)
            || !currentFired.TryGetValue(key, out var value)) return;
        if (!DateTimeOffset.TryParse(value, out var firedAt))
        {
            throw new InvalidDataException("稼働DBの通知済み日時が不正なため、復元前のDBは変更していません。");
        }
        if (!restoredFired.TryGetValue(key, out var existing)
            || !DateTimeOffset.TryParse(existing, out var restoredAt)
            || firedAt > restoredAt)
        {
            restoredFired[key] = value;
        }
    }

    private static void MergeMatchingSnoozeState(
        string key,
        ReminderDeliveryAttempt attempt,
        IReadOnlyDictionary<string, string> currentSnoozed,
        IDictionary<string, string> restoredSnoozed)
    {
        if (attempt.State != ReminderDeliveryAttemptState.RetryScheduled
            || !currentSnoozed.TryGetValue(key, out var value)) return;
        if (!DateTimeOffset.TryParse(value, out var snoozeUntil) || snoozeUntil <= attempt.UpdatedAt)
        {
            throw new InvalidDataException("稼働DBの再通知予約日時が不正なため、復元前のDBは変更していません。");
        }
        restoredSnoozed[key] = value;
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

    private async Task MoveFileWithRetryAsync(string sourcePath, string destinationPath, bool overwrite, CancellationToken cancellationToken)
    {
        const int maxAttempts = 5;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                SqliteConnection.ClearAllPools();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                _fileOperations.Move(sourcePath, destinationPath, overwrite);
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

/// <summary>Restore failed and at least one displaced live file could not be moved back.</summary>
public sealed class BackupRestoreRecoveryException : IOException
{
    public BackupRestoreRecoveryException(string databasePath, IReadOnlyList<string> recoveryFiles,
        Exception restoreFailure, IReadOnlyList<Exception> rollbackFailures)
        : base($"バックアップ復元に失敗し、元データの完全なロールバックにも失敗しました。アプリを再起動する前に、復旧ファイルを保全してください。DB: {databasePath} 復旧ファイル: {string.Join(", ", recoveryFiles)}",
            new AggregateException(new[] { restoreFailure }.Concat(rollbackFailures)))
    {
        DatabasePath = databasePath;
        RecoveryFiles = recoveryFiles;
        RestoreFailure = restoreFailure;
        RollbackFailures = rollbackFailures;
    }

    public string DatabasePath { get; }
    public IReadOnlyList<string> RecoveryFiles { get; }
    public Exception RestoreFailure { get; }
    public IReadOnlyList<Exception> RollbackFailures { get; }
}

public interface IBackupFileOperations
{
    void BeforeSwap(string databasePath) { }
    void Move(string sourcePath, string destinationPath, bool overwrite);
}

internal sealed class PhysicalBackupFileOperations : IBackupFileOperations
{
    public static PhysicalBackupFileOperations Instance { get; } = new();

    private PhysicalBackupFileOperations() { }

    public void Move(string sourcePath, string destinationPath, bool overwrite) =>
        File.Move(sourcePath, destinationPath, overwrite);
}

/// <summary>Limits applied to untrusted backup archives. Limits are injectable for bounded synthetic tests.</summary>
public sealed record BackupArchiveLimits(
    long MaximumArchiveBytes,
    int MaximumEntryCount,
    long MaximumManifestBytes,
    long MaximumDatabaseBytes,
    long RestoreSpaceReserveBytes)
{
    // A 4 GiB database covers large personal calendars while bounding decompression and temp-file use.
    // Restore needs an extracted copy and a prepared SQLite copy; the existing database is moved aside.
    public static BackupArchiveLimits Default { get; } = new(
        MaximumArchiveBytes: 4L * 1024 * 1024 * 1024 + 64L * 1024 * 1024,
        MaximumEntryCount: 16,
        MaximumManifestBytes: 64 * 1024,
        MaximumDatabaseBytes: 4L * 1024 * 1024 * 1024,
        RestoreSpaceReserveBytes: 64L * 1024 * 1024);
}
