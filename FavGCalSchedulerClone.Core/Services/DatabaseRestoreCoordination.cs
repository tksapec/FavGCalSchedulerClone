using System.Security.Cryptography;
using System.Text;

namespace FavGCalSchedulerClone.Core.Services;

/// <summary>
/// Coordinates ordinary database connections and restore swaps across repositories and processes.
/// Connection leases live for the SqliteConnection lifetime; restore intent prevents new leases and
/// waits for all existing leases to close before touching the database generation.
/// </summary>
public static class DatabaseRestoreCoordination
{
    private const string FileSuffix = ".restore-coordination";
    private const int PollIntervalMilliseconds = 25;

    public static DatabaseRestoreConnectionLease EnterConnection(string databasePath)
    {
        var fullPath = NormalizePath(databasePath);
        var gateName = GetGateName(fullPath);
        using var gate = EnterGate(gateName);

        DatabaseRestoreRecoveryJournal.ThrowIfPending(fullPath);
        RemoveStaleIntentIfPresent(fullPath);

        var leasePath = GetConnectionLeasePath(fullPath);
        var lease = new FileStream(leasePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            bufferSize: 128, FileOptions.WriteThrough);
        try
        {
            var record = Encoding.UTF8.GetBytes($"pid={Environment.ProcessId};created={DateTimeOffset.UtcNow:O}");
            lease.Write(record);
            lease.Flush(flushToDisk: true);
            return new DatabaseRestoreConnectionLease(lease, leasePath);
        }
        catch
        {
            lease.Dispose();
            TryDelete(leasePath);
            throw;
        }
    }

    public static async Task<DatabaseRestoreExclusiveLease> EnterRestoreAsync(
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        var fullPath = NormalizePath(databasePath);
        var directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);
        var intentPath = GetIntentPath(fullPath);
        FileStream? intent = null;
        var gateName = GetGateName(fullPath);
        try
        {
            using (EnterGate(gateName))
            {
                DatabaseRestoreRecoveryJournal.ThrowIfPending(fullPath);
                RemoveStaleIntentIfPresent(fullPath);
                intent = new FileStream(intentPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    bufferSize: 128, FileOptions.WriteThrough);
                var record = Encoding.UTF8.GetBytes($"pid={Environment.ProcessId};created={DateTimeOffset.UtcNow:O}");
                intent.Write(record);
                intent.Flush(flushToDisk: true);
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!HasLiveConnectionLeases(fullPath))
                {
                    return new DatabaseRestoreExclusiveLease(intent, intentPath, gateName);
                }

                await Task.Delay(PollIntervalMilliseconds, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            if (intent is not null) DeleteIntentUnderGate(intent, intentPath, gateName);
            throw;
        }
    }

    private static bool HasLiveConnectionLeases(string databasePath)
    {
        var hasLiveLeases = false;
        foreach (var leasePath in Directory.EnumerateFiles(
                     Path.GetDirectoryName(databasePath)!,
                     Path.GetFileName(databasePath) + FileSuffix + "-*.lease"))
        {
            try
            {
                using (new FileStream(leasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                TryDelete(leasePath);
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (IOException)
            {
                hasLiveLeases = true;
            }
            catch (UnauthorizedAccessException)
            {
                // An unverifiable lease must keep the restore blocked.
                hasLiveLeases = true;
            }
        }

        return hasLiveLeases;
    }

    private static void RemoveStaleIntentIfPresent(string databasePath)
    {
        var intentPath = GetIntentPath(databasePath);
        if (!File.Exists(intentPath)) return;

        try
        {
            using (new FileStream(intentPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            TryDelete(intentPath);
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (IOException exception)
        {
            throw new DatabaseRestoreInProgressException(databasePath, exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new DatabaseRestoreInProgressException(databasePath, exception);
        }
    }

    private static IDisposable EnterGate(string name)
    {
        var gate = new Mutex(initiallyOwned: false, name);
        try
        {
            try
            {
                gate.WaitOne();
            }
            catch (AbandonedMutexException)
            {
                // The process that held the short critical section died. The durable journal
                // and lease files below still determine whether opening is safe.
            }

            return new MutexGateLease(gate);
        }
        catch
        {
            gate.Dispose();
            throw;
        }
    }

    internal static IDisposable EnterGateForLease(string name) => EnterGate(name);

    private static void DeleteIntentUnderGate(FileStream intent, string path, string gateName)
    {
        using (EnterGate(gateName))
        {
            intent.Dispose();
            TryDelete(path);
        }
    }

    private static string NormalizePath(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        return Path.GetFullPath(databasePath);
    }

    private static string GetGateName(string databasePath)
    {
        var identityPath = OperatingSystem.IsWindows() ? databasePath.ToUpperInvariant() : databasePath;
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identityPath)));
        return $"FavGCalSchedulerClone.DatabaseRestore.{digest}";
    }

    private static string GetIntentPath(string databasePath) => databasePath + FileSuffix + ".intent";

    private static string GetConnectionLeasePath(string databasePath) =>
        databasePath + FileSuffix + "-" + Guid.NewGuid().ToString("N") + ".lease";

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class MutexGateLease(Mutex mutex) : IDisposable
    {
        private Mutex? _mutex = mutex;

        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _mutex, null);
            if (current is null) return;
            try { current.ReleaseMutex(); }
            finally { current.Dispose(); }
        }
    }
}

public sealed class DatabaseRestoreConnectionLease : IDisposable
{
    private FileStream? _stream;
    private readonly string _path;

    internal DatabaseRestoreConnectionLease(FileStream stream, string path)
    {
        _stream = stream;
        _path = path;
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _stream, null)?.Dispose();
        try { File.Delete(_path); }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed class DatabaseRestoreExclusiveLease : IDisposable
{
    private FileStream? _stream;
    private readonly string _path;
    private readonly string _gateName;

    internal DatabaseRestoreExclusiveLease(FileStream stream, string path, string gateName)
    {
        _stream = stream;
        _path = path;
        _gateName = gateName;
    }

    public void Dispose()
    {
        using (DatabaseRestoreCoordination.EnterGateForLease(_gateName))
        {
            var stream = Interlocked.Exchange(ref _stream, null);
            if (stream is null) return;

            stream.Dispose();
            try { File.Delete(_path); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

public sealed class DatabaseRestoreInProgressException : IOException
{
    public DatabaseRestoreInProgressException(string databasePath, Exception? innerException = null)
        : base("データベースのバックアップ復元中のため、接続できません。", innerException)
    {
    }
}
