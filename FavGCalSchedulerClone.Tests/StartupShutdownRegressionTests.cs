namespace FavGCalSchedulerClone.Tests;

public sealed class StartupShutdownRegressionTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory,
        "..", "..", "..", ".."));

    [Fact]
    public async Task StartupInitialization_RechecksDisposedStateAcrossAsyncStages()
    {
        var source = await File.ReadAllTextAsync(Path.Combine(
            Root,
            "FavGCalSchedulerClone.App",
            "Services",
            "ApplicationStartupService.cs"));
        var viewModelAwait = source.IndexOf("await _viewModel.InitializeAsync()", StringComparison.Ordinal);
        var notifierStart = source.IndexOf("_reminderService.SetNotifier", viewModelAwait, StringComparison.Ordinal);
        var reminderAwait = source.IndexOf("await _reminderService.StartAsync(cancellationToken)", notifierStart, StringComparison.Ordinal);
        var timerStart = source.IndexOf("_automaticSyncTimer.Start()", reminderAwait, StringComparison.Ordinal);

        Assert.True(viewModelAwait >= 0 && notifierStart > viewModelAwait);
        Assert.True(reminderAwait > notifierStart && timerStart > reminderAwait);
        Assert.Contains("if (_disposed)", source[viewModelAwait..notifierStart], StringComparison.Ordinal);
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();", source[viewModelAwait..notifierStart], StringComparison.Ordinal);
        Assert.Contains("if (_disposed)", source[reminderAwait..timerStart], StringComparison.Ordinal);
        Assert.Contains("if (_disposed)", source[timerStart..], StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartupErrors_DoNotShowModalDialogsAfterServiceDisposal()
    {
        var source = await File.ReadAllTextAsync(Path.Combine(
            Root,
            "FavGCalSchedulerClone.App",
            "Services",
            "ApplicationStartupService.cs"));

        Assert.Contains("if (_disposed)", source, StringComparison.Ordinal);
        Assert.Contains("MessageBox.Show", source, StringComparison.Ordinal);
        Assert.Contains("return;", source, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ViewModelInitializationFailure_StopsAndPropagatesTheStartupSequence()
    {
        var source = await File.ReadAllTextAsync(Path.Combine(
            Root,
            "FavGCalSchedulerClone.App",
            "Services",
            "ApplicationStartupService.cs"));

        source = source.ReplaceLineEndings("\n");

        Assert.Contains(
            "MessageBox.Show(owner, AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.Startup), \"初期化エラー\", MessageBoxButton.OK, MessageBoxImage.Error);\n                throw;",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task TrayExit_DoesNotDisposeApplicationServicesWhileDatabaseMaintenanceIsRunning()
    {
        var source = await File.ReadAllTextAsync(Path.Combine(
            Root,
            "FavGCalSchedulerClone.App",
            "App.xaml.cs"));
        var methodStart = source.IndexOf("private async void ExitFromTray()", StringComparison.Ordinal);
        var nextMethod = source.IndexOf("private void UpdateTrayDateIcon()", methodStart, StringComparison.Ordinal);
        Assert.True(methodStart >= 0 && nextMethod > methodStart);
        var method = source[methodStart..nextMethod];

        var maintenanceCheck = method.IndexOf("IsDatabaseMaintenanceInProgress", StringComparison.Ordinal);
        var exitingLatch = method.IndexOf("_isExiting = true;", StringComparison.Ordinal);
        var shutdown = method.IndexOf("Shutdown();", StringComparison.Ordinal);

        Assert.True(maintenanceCheck >= 0 && maintenanceCheck < exitingLatch,
            "Tray exit must refuse shutdown before latching _isExiting while restore/database maintenance is still active.");
        Assert.True(shutdown > exitingLatch,
            "Shutdown must only be reached after the maintenance guard has allowed exit.");
    }

    [Fact]
    public async Task FirstWindowClose_ExplainsTrayHideAndExitActions()
    {
        var source = await File.ReadAllTextAsync(Path.Combine(
            Root,
            "FavGCalSchedulerClone.App",
            "MainWindow.xaml.cs"));

        Assert.Contains("NotifyFirstTrayClose();", source, StringComparison.Ordinal);
        var notification = await File.ReadAllTextAsync(Path.Combine(
            Root,
            "FavGCalSchedulerClone.App",
            "MainWindow.TrayCloseNotification.cs"));
        Assert.Contains("HasShownTrayCloseNotification", notification, StringComparison.Ordinal);
        Assert.Contains("このウィンドウを閉じてもアプリは終了せず、通知領域に常駐します", notification, StringComparison.Ordinal);
        Assert.Contains("アイコンを右クリックして「終了」", notification, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AppExit_DoesNotFlushDefaultSettingsBeforeStartupInitializationCompletes()
    {
        var source = await File.ReadAllTextAsync(Path.Combine(
            Root,
            "FavGCalSchedulerClone.App",
            "App.xaml.cs"));
        var methodStart = source.IndexOf("private async void ExitFromTray()", StringComparison.Ordinal);
        var nextMethod = source.IndexOf("private void UpdateTrayDateIcon()", methodStart, StringComparison.Ordinal);
        Assert.True(methodStart >= 0 && nextMethod > methodStart);
        var method = source[methodStart..nextMethod];

        var startupGuard = method.IndexOf("_startupInitializationCompleted", StringComparison.Ordinal);
        var flush = method.IndexOf("FlushDisplayMonthPersistenceAsync", StringComparison.Ordinal);

        Assert.True(startupGuard >= 0 && startupGuard < flush,
            "Exit during startup must not persist the MainViewModel's default AppSettings before stored settings have loaded.");
        Assert.Contains("viewModel.StopAndDrainForShutdownAsync(token)", method, StringComparison.Ordinal);
        Assert.Contains("Task DrainAsync(CancellationToken token) => Task.WhenAll(", method, StringComparison.Ordinal);
        Assert.Contains("startup.StopAsync(token)", method, StringComparison.Ordinal);
        Assert.Contains("_activationServer?.StopAsync(token)", method, StringComparison.Ordinal);
        Assert.DoesNotContain("GetAwaiter().GetResult()", source, StringComparison.Ordinal);
    }
}
