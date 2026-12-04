using System.Diagnostics;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class BackupRestoreProcessCrashTests
{
    [Theory]
    [InlineData("database")]
    [InlineData("wal")]
    [InlineData("shm")]
    [InlineData("prepared")]
    public async Task RestoreCrashInChildProcess_LeavesJournalAndBlocksFreshRepository(string stage)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"restore-process-crash-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        var signalPath = Path.Combine(directory, "crash.signal");
        var assemblyMarker = Path.Combine(directory, "child-assembly.txt");
        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await source.SaveSettingValueAsync("generation", "backup-generation");
            await new BackupService().CreateBackupAsync(sourcePath, backupPath);
            var target = new CalendarRepository(targetPath);
            await target.InitializeAsync();
            await target.SaveSettingValueAsync("generation", "original-generation");
            SqliteConnection.ClearAllPools();
            var originalDatabase = await File.ReadAllBytesAsync(targetPath);
            var walContents = new byte[] { 0x31, 0x32, 0x33 };
            var shmContents = new byte[] { 0x41, 0x42, 0x43 };

            using var process = StartCrashProbe(directory, targetPath, backupPath, signalPath, assemblyMarker, stage, walContents, shmContents);
            try
            {
                var signaled = await WaitForFileOrExitAsync(signalPath, process, TimeSpan.FromSeconds(45));
                var output = process.HasExited ? await ReadOutputAsync(process) : "";
                Assert.True(signaled, $"Restore probe did not reach stage '{stage}'. {output}");
                Assert.Equal(Path.GetFullPath(typeof(BackupRestoreProcessCrashTests).Assembly.Location),
                    Path.GetFullPath(await File.ReadAllTextAsync(assemblyMarker)));
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
            }

            var journalPath = DatabaseRestoreRecoveryJournal.GetPath(targetPath);
            Assert.True(File.Exists(journalPath));
            var journal = System.Text.Json.JsonSerializer.Deserialize<DatabaseRestoreRecoveryRecord>(await File.ReadAllTextAsync(journalPath));
            Assert.NotNull(journal);
            var rollbackDatabase = journal!.RecoveryPaths.First(path => path.Contains("restore-backup-", StringComparison.Ordinal) && !path.EndsWith("-wal") && !path.EndsWith("-shm"));
            Assert.Equal(originalDatabase, await File.ReadAllBytesAsync(rollbackDatabase));

            switch (stage)
            {
                case "database":
                    Assert.False(File.Exists(targetPath));
                    Assert.Equal(walContents, await File.ReadAllBytesAsync(targetPath + "-wal"));
                    Assert.Equal(shmContents, await File.ReadAllBytesAsync(targetPath + "-shm"));
                    break;
                case "wal":
                    Assert.False(File.Exists(targetPath));
                    Assert.Equal(walContents, await File.ReadAllBytesAsync(rollbackDatabase + "-wal"));
                    Assert.Equal(shmContents, await File.ReadAllBytesAsync(targetPath + "-shm"));
                    break;
                case "shm":
                    Assert.False(File.Exists(targetPath));
                    Assert.Equal(walContents, await File.ReadAllBytesAsync(rollbackDatabase + "-wal"));
                    Assert.Equal(shmContents, await File.ReadAllBytesAsync(rollbackDatabase + "-shm"));
                    break;
                case "prepared":
                    Assert.True(File.Exists(targetPath));
                    Assert.Equal(walContents, await File.ReadAllBytesAsync(rollbackDatabase + "-wal"));
                    Assert.Equal(shmContents, await File.ReadAllBytesAsync(rollbackDatabase + "-shm"));
                    break;
            }

            var freshRepository = new CalendarRepository(targetPath);
            await Assert.ThrowsAsync<DatabaseRestoreRecoveryPendingException>(() => freshRepository.InitializeAsync());
            Assert.True(File.Exists(journalPath));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestoreCrashProbe_ChildModeBlocksAfterConfiguredSwapBoundary()
    {
        if (Environment.GetEnvironmentVariable("FAVGCAL_RESTORE_CRASH_PROBE") != "1") return;
        var databasePath = Environment.GetEnvironmentVariable("FAVGCAL_RESTORE_CRASH_DB")!;
        var backupPath = Environment.GetEnvironmentVariable("FAVGCAL_RESTORE_CRASH_BACKUP")!;
        var signalPath = Environment.GetEnvironmentVariable("FAVGCAL_RESTORE_CRASH_SIGNAL")!;
        var stage = Environment.GetEnvironmentVariable("FAVGCAL_RESTORE_CRASH_STAGE")!;
        var assemblyMarker = Environment.GetEnvironmentVariable("FAVGCAL_RESTORE_CRASH_ASSEMBLY_MARKER")!;
        await File.WriteAllTextAsync(assemblyMarker, typeof(BackupRestoreProcessCrashTests).Assembly.Location);
        await new BackupService(fileOperations: new CrashBoundaryFileOperations(databasePath, signalPath, stage))
            .RestoreBackupAsync(backupPath, databasePath);
        throw new InvalidOperationException("The configured restore crash boundary was not reached.");
    }

    private static Process StartCrashProbe(string directory, string databasePath, string backupPath,
        string signalPath, string assemblyMarker, string stage, byte[] walContents, byte[] shmContents)
    {
        var root = FindRepositoryRoot();
        var testAssemblyPath = Path.GetFullPath(typeof(BackupRestoreProcessCrashTests).Assembly.Location);
        var dotnetName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var dotnetPath = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? "", dotnetName);
        if (!File.Exists(dotnetPath)) dotnetPath = dotnetName;
        var startInfo = new ProcessStartInfo(dotnetPath)
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("vstest");
        startInfo.ArgumentList.Add(testAssemblyPath);
        startInfo.ArgumentList.Add("--TestCaseFilter:FullyQualifiedName~RestoreCrashProbe_ChildModeBlocksAfterConfiguredSwapBoundary");
        startInfo.Environment["FAVGCAL_RESTORE_CRASH_PROBE"] = "1";
        startInfo.Environment["FAVGCAL_RESTORE_CRASH_DB"] = databasePath;
        startInfo.Environment["FAVGCAL_RESTORE_CRASH_BACKUP"] = backupPath;
        startInfo.Environment["FAVGCAL_RESTORE_CRASH_SIGNAL"] = signalPath;
        startInfo.Environment["FAVGCAL_RESTORE_CRASH_STAGE"] = stage;
        startInfo.Environment["FAVGCAL_RESTORE_CRASH_ASSEMBLY_MARKER"] = assemblyMarker;
        startInfo.Environment["FAVGCAL_RESTORE_CRASH_WAL"] = Convert.ToBase64String(walContents);
        startInfo.Environment["FAVGCAL_RESTORE_CRASH_SHM"] = Convert.ToBase64String(shmContents);
        return Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start isolated restore probe process.");
    }

    private static async Task<bool> WaitForFileOrExitAsync(string signalPath, Process process, TimeSpan timeout)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < timeout)
        {
            if (File.Exists(signalPath)) return true;
            if (process.HasExited) return false;
            await Task.Delay(25);
        }
        if (!process.HasExited) process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync();
        throw new TimeoutException($"Restore crash probe timed out. {await ReadOutputAsync(process)}");
    }

    private static async Task<string> ReadOutputAsync(Process process) =>
        (await process.StandardOutput.ReadToEndAsync()) + Environment.NewLine + (await process.StandardError.ReadToEndAsync());

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "FavGCalSchedulerClone.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("Could not locate the repository root for the child process test.");
    }

    private sealed class CrashBoundaryFileOperations(string databasePath, string signalPath, string stage) : IBackupFileOperations
    {
        public void BeforeSwap(string currentDatabasePath)
        {
            Assert.Equal(databasePath, currentDatabasePath);
            File.WriteAllBytes(databasePath + "-wal", Convert.FromBase64String(Environment.GetEnvironmentVariable("FAVGCAL_RESTORE_CRASH_WAL")!));
            File.WriteAllBytes(databasePath + "-shm", Convert.FromBase64String(Environment.GetEnvironmentVariable("FAVGCAL_RESTORE_CRASH_SHM")!));
        }

        public void Move(string sourcePath, string destinationPath, bool overwrite)
        {
            File.Move(sourcePath, destinationPath, overwrite);
            var reached = stage switch
            {
                "database" => sourcePath == databasePath,
                "wal" => sourcePath == databasePath + "-wal",
                "shm" => sourcePath == databasePath + "-shm",
                "prepared" => sourcePath.Contains("restore-prepared-", StringComparison.Ordinal) && destinationPath == databasePath,
                _ => false
            };
            if (!reached) return;
            File.WriteAllText(signalPath, stage);
            Thread.Sleep(Timeout.Infinite);
        }
    }
}
