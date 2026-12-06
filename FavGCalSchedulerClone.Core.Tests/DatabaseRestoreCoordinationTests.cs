using System.Diagnostics;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class DatabaseRestoreCoordinationTests
{
    [Fact]
    public async Task ExclusiveLease_DoubleDisposeDoesNotDeleteNextOwnersIntent()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"restore-intent-ownership-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "calendar.db");
        try
        {
            var ownerA = await DatabaseRestoreCoordination.EnterRestoreAsync(databasePath);
            ownerA.Dispose();

            using var ownerB = await DatabaseRestoreCoordination.EnterRestoreAsync(databasePath);
            ownerA.Dispose();

            Assert.Throws<DatabaseRestoreInProgressException>(() => DatabaseRestoreCoordination.EnterConnection(databasePath));
            ownerB.Dispose();

            using var connection = DatabaseRestoreCoordination.EnterConnection(databasePath);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task OpenConnectionSetupFailureClosesSqliteHandleBeforeReleasingLease()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"restore-open-cleanup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "calendar.db");
        using var allowCloseToFinish = new ManualResetEventSlim();
        var closeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var repository = new CalendarRepository(databasePath)
            {
                ConnectionOpenedForTest = () => throw new InvalidOperationException("synthetic collation setup failure"),
                ConnectionClosedForTest = () =>
                {
                    closeEntered.TrySetResult();
                    if (!allowCloseToFinish.Wait(TimeSpan.FromSeconds(10)))
                        throw new TimeoutException("test did not release connection cleanup barrier");
                }
            };

            var open = Task.Run(() => Assert.Throws<InvalidOperationException>(() => repository.OpenConnection()));
            await closeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150)))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    DatabaseRestoreCoordination.EnterRestoreAsync(databasePath, cancellation.Token));
            }

            allowCloseToFinish.Set();
            Assert.Equal("synthetic collation setup failure", (await open).Message);
            repository.ConnectionOpenedForTest = null;
            repository.ConnectionClosedForTest = null;
            using var restore = await DatabaseRestoreCoordination.EnterRestoreAsync(databasePath);
        }
        finally
        {
            allowCloseToFinish.Set();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestoreWaitsForRepositoryConnectionInAnotherProcessAndBlocksNewRepositories()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"restore-coordination-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "calendar.db");
        var signalPath = Path.Combine(directory, "connection-held.signal");
        try
        {
            var initialRepository = new CalendarRepository(databasePath);
            await initialRepository.InitializeAsync();
            await initialRepository.SaveSettingsAsync(new FavGCalSchedulerClone.App.Models.AppSettings { StartupTabIndex = 2 });

            using var child = StartConnectionHolder(databasePath, signalPath);
            try
            {
                await WaitForSignalAsync(signalPath, child, TimeSpan.FromSeconds(15));
                using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    DatabaseRestoreCoordination.EnterRestoreAsync(databasePath, cancellation.Token));
                Assert.False(child.HasExited);
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
            }

            using (await DatabaseRestoreCoordination.EnterRestoreAsync(databasePath))
            {
                await Assert.ThrowsAsync<DatabaseRestoreInProgressException>(() =>
                    DatabaseRestoreCoordination.EnterRestoreAsync(databasePath));
                await Assert.ThrowsAsync<DatabaseRestoreInProgressException>(() =>
                    new CalendarRepository(databasePath).InitializeAsync());
            }

            var reopened = new CalendarRepository(databasePath);
            await reopened.InitializeAsync();
            Assert.Equal(2, (await reopened.LoadSettingsAsync()).StartupTabIndex);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task BackupRestoreBlocksNewRepositoryConnectionsDuringTheFileSwap()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"restore-swap-coordination-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "calendar.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        try
        {
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await source.SaveSettingsAsync(new FavGCalSchedulerClone.App.Models.AppSettings { StartupTabIndex = 1 });
            var target = new CalendarRepository(targetPath);
            await target.InitializeAsync();
            await target.SaveSettingsAsync(new FavGCalSchedulerClone.App.Models.AppSettings { StartupTabIndex = 5 });
            await new BackupService().CreateBackupAsync(sourcePath, backupPath);

            var fileOperations = new BlockingBackupFileOperations();
            var restore = new BackupService(fileOperations: fileOperations).RestoreBackupAsync(backupPath, targetPath);
            try
            {
                await fileOperations.SwapEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await Assert.ThrowsAsync<DatabaseRestoreInProgressException>(() =>
                    new CalendarRepository(targetPath).InitializeAsync());
            }
            finally
            {
                fileOperations.AllowSwap.Set();
            }

            await restore;
            Assert.Equal(1, (await new CalendarRepository(targetPath).LoadSettingsAsync()).StartupTabIndex);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static Process StartConnectionHolder(string databasePath, string signalPath)
    {
        var root = FindRepositoryRoot();
        var configuration = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!.Name;
        var probeName = "FavGCalSchedulerClone.DatabaseRestoreCoordinationProbe";
        var projectOutputPath = Path.Combine(root, "FavGCalSchedulerClone.DatabaseRestoreCoordinationProbe", "bin",
            configuration, "net10.0", probeName + ".dll");
        var testOutputAppHostPath = Path.Combine(AppContext.BaseDirectory, probeName + (OperatingSystem.IsWindows() ? ".exe" : ""));
        var helperPath = File.Exists(projectOutputPath) ? projectOutputPath : testOutputAppHostPath;
        if (!File.Exists(helperPath)) throw new FileNotFoundException("Restore coordination probe was not built.", helperPath);

        var isManagedAssembly = Path.GetExtension(helperPath).Equals(".dll", StringComparison.OrdinalIgnoreCase);
        var dotnetName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var dotnetPath = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? "", dotnetName);
        if (!File.Exists(dotnetPath)) dotnetPath = dotnetName;
        var startInfo = new ProcessStartInfo(isManagedAssembly ? dotnetPath : helperPath)
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (isManagedAssembly) startInfo.ArgumentList.Add(helperPath);
        startInfo.ArgumentList.Add(databasePath);
        startInfo.ArgumentList.Add(signalPath);
        return Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start isolated repository connection probe.");
    }

    private static async Task WaitForSignalAsync(string signalPath, Process process, TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < timeout)
        {
            if (File.Exists(signalPath)) return;
            if (process.HasExited) break;
            await Task.Delay(25);
        }

        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }

        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        throw new TimeoutException($"Repository connection probe did not open: {output} {error}");
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FavGCalSchedulerClone.sln"))) return directory.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root for the child process test.");
    }

    private sealed class BlockingBackupFileOperations : IBackupFileOperations
    {
        public TaskCompletionSource SwapEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim AllowSwap { get; } = new();

        public void BeforeSwap(string databasePath)
        {
            SwapEntered.TrySetResult();
            if (!AllowSwap.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release backup swap barrier.");
        }

        public void Move(string sourcePath, string destinationPath, bool overwrite) =>
            File.Move(sourcePath, destinationPath, overwrite);
    }
}
