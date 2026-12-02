using System.Text.Json;

namespace FavGCalSchedulerClone.Core.Services;

public sealed record DatabaseRestoreRecoveryRecord(
    int FormatVersion,
    string DatabasePath,
    DateTimeOffset CreatedAt,
    bool OriginalDatabaseExisted,
    bool OriginalWalExisted,
    bool OriginalShmExisted,
    IReadOnlyList<string> RecoveryPaths);

/// <summary>Durable fail-closed marker for an interrupted database restore swap.</summary>
public static class DatabaseRestoreRecoveryJournal
{
    public const int CurrentFormatVersion = 1;
    public const long MaximumJournalBytes = 64 * 1024;
    public const string FileSuffix = ".restore-recovery.json";

    public static string GetPath(string databasePath) => Path.GetFullPath(databasePath) + FileSuffix;

    public static void WritePending(string databasePath, IEnumerable<string> recoveryPaths,
        bool originalDatabaseExisted, bool originalWalExisted, bool originalShmExisted)
    {
        var fullDatabasePath = Path.GetFullPath(databasePath);
        var journalPath = GetPath(fullDatabasePath);
        if (File.Exists(journalPath))
        {
            ThrowIfPending(fullDatabasePath);
        }

        var directory = Path.GetDirectoryName(journalPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = journalPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var paths = recoveryPaths.Select(Path.GetFullPath).Append(journalPath)
            .Distinct(StringComparer.Ordinal).ToArray();
        var record = new DatabaseRestoreRecoveryRecord(
            CurrentFormatVersion, fullDatabasePath, DateTimeOffset.UtcNow,
            originalDatabaseExisted, originalWalExisted, originalShmExisted, paths);

        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                       FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, record);
                stream.Flush(flushToDisk: true);
            }

            // Same-directory rename keeps the marker either absent or complete.
            File.Move(temporaryPath, journalPath, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    public static void ClearPending(string databasePath) => File.Delete(GetPath(databasePath));

    public static void ThrowIfPending(string databasePath)
    {
        var journalPath = GetPath(databasePath);
        FileStream stream;
        try
        {
            // Opening directly distinguishes an absent marker from an inaccessible file
            // or a directory placed at the marker path. File.Exists can silently return
            // false for those unsafe states, which could allow SQLite to create a DB.
            stream = new FileStream(journalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException)
        {
            return;
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new DatabaseRestoreRecoveryPendingException(
                journalPath,
                [journalPath],
                $"バックアップ復元保護マーカーを安全に確認できないため、DBを新規作成・移行・同期せず停止しました。マーカーを削除せず、復旧確認を行ってください: {journalPath}",
                exception);
        }

        DatabaseRestoreRecoveryRecord? record = null;
        Exception? readFailure = null;
        try
        {
            using (stream)
            {
                if (stream.Length > MaximumJournalBytes)
                    throw new InvalidDataException("復元保護マーカーがサイズ上限を超えています。");

                record = JsonSerializer.Deserialize<DatabaseRestoreRecoveryRecord>(stream);
            }

            if (record is null
                || record.FormatVersion != CurrentFormatVersion
                || !string.Equals(Path.GetFullPath(record.DatabasePath), Path.GetFullPath(databasePath), StringComparison.Ordinal)
                || record.RecoveryPaths is null
                || record.RecoveryPaths.Count == 0
                || record.RecoveryPaths.Any(path => string.IsNullOrWhiteSpace(path)
                    || path.Length > 4096
                    || !Path.IsPathFullyQualified(path)))
            {
                throw new InvalidDataException("復元保護マーカーの内容が不正です。");
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or ArgumentException or NotSupportedException)
        {
            readFailure = exception;
        }

        IReadOnlyList<string> recoveryFiles = readFailure is null && record is not null
            ? record.RecoveryPaths
            : [journalPath];
        var details = string.Join(Environment.NewLine, recoveryFiles.Select(path => $"・{path}"));
        var message = readFailure is null
            ? $"前回のバックアップ復元が完了していません。DBを新規作成・移行・同期せず停止しました。復旧マーカー: {journalPath}{Environment.NewLine}確認対象:{Environment.NewLine}{details}"
            : $"バックアップ復元保護マーカーを読み取れないため、DBを新規作成・移行・同期せず停止しました。マーカーを削除せず、復旧確認を行ってください: {journalPath}";
        throw new DatabaseRestoreRecoveryPendingException(journalPath, recoveryFiles, message, readFailure);
    }
}

public sealed class DatabaseRestoreRecoveryPendingException : IOException
{
    public DatabaseRestoreRecoveryPendingException(string journalPath, IReadOnlyList<string> recoveryPaths,
        string message, Exception? innerException = null)
        : base(message, innerException)
    {
        JournalPath = journalPath;
        RecoveryPaths = recoveryPaths;
    }

    public string JournalPath { get; }
    public IReadOnlyList<string> RecoveryPaths { get; }
}
