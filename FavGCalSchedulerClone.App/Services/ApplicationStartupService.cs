using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using FavGCalSchedulerClone.App;
using FavGCalSchedulerClone.App.ViewModels;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.App.Services;

public sealed class ApplicationStartupService : IApplicationStartupService, IDisposable, IAsyncDisposable
{
    private readonly MainViewModel _viewModel;
    private readonly ReminderNotificationService _reminderService;
    private readonly DispatcherTimer _automaticSyncTimer;
    private readonly IAppLogger? _logger;
    private readonly AsyncOperationTracker _operations = new();
    private readonly object _initializationSync = new();
    private Task? _initializationTask;
    private Window? _ownerWindow;
    private bool _disposed;
    private bool _viewModelInitialized;
    private int _automaticSyncRunning;

    public ApplicationStartupService(MainViewModel viewModel, ReminderNotificationService reminderService, IAppLogger? logger = null)
    {
        _viewModel = viewModel;
        _reminderService = reminderService;
        _logger = logger;
        _automaticSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _automaticSyncTimer.Tick += AutomaticSyncTimer_Tick;
    }

    public Task InitializeAsync(Window? owner, Func<IReminderNotifier> notifierFactory)
    {
        lock (_initializationSync)
        {
            if (_disposed) return Task.CompletedTask;
            _ownerWindow = owner;
            if (_initializationTask is { IsFaulted: true } or { IsCanceled: true })
            {
                _initializationTask = null;
            }
            return _initializationTask ??= _operations.TryStart(token => InitializeCoreAsync(owner, notifierFactory, token))
                ?? Task.CompletedTask;
        }
    }

    private async Task InitializeCoreAsync(Window? owner, Func<IReminderNotifier> notifierFactory, CancellationToken cancellationToken)
    {
        var ownerWasEnabled = owner?.IsEnabled;
        if (owner is not null)
        {
            owner.IsEnabled = false;
        }
        try
        {
            try
            {
                if (!_viewModelInitialized)
                {
                    await _viewModel.InitializeAsync();
                    cancellationToken.ThrowIfCancellationRequested();
                    _viewModelInitialized = true;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Main view model initialization failed.");
                if (_disposed)
                {
                    return;
                }

                MessageBox.Show(owner, AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.Startup), "初期化エラー", MessageBoxButton.OK, MessageBoxImage.Error);
                throw;
            }

            if (_disposed)
            {
                return;
            }

            try
            {
                _reminderService.SetNotifier(notifierFactory());
                await _reminderService.StartAsync(cancellationToken);
                if (_disposed || cancellationToken.IsCancellationRequested)
                {
                    await _reminderService.StopAsync();
                    return;
                }

                _viewModel.Status = "通知監視を開始しました";
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.GetType().FullName);
                _logger?.LogError(ex, "Reminder monitoring startup failed.");
                if (_disposed || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                MessageBox.Show(owner, AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.ReminderStartup), "通知エラー", MessageBoxButton.OK, MessageBoxImage.Error);
                throw;
            }

            if (_disposed)
            {
                return;
            }

            try
            {
                if (!AppPaths.IsAcceptanceMode)
                {
                    _automaticSyncTimer.Start();
                }
                if (_disposed)
                {
                    _automaticSyncTimer.Stop();
                    return;
                }

                if (owner is MainWindow mainWindow)
                {
                    mainWindow.StartOperationalStatusRefresh();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.GetType().FullName);
                _logger?.LogError(ex, "Post-startup timer initialization failed.");
            }
        }
        finally
        {
            if (owner is not null
                && ownerWasEnabled is not null
                && !_disposed
                && !_viewModel.IsDatabaseMaintenanceInProgress
                && !_viewModel.IsDatabaseRestartRequired)
            {
                owner.IsEnabled = ownerWasEnabled.Value;
            }
        }
    }

    public void Stop()
    {
        _ = StopWithoutThrowAsync();
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_initializationSync)
        {
            _disposed = true;
            _automaticSyncTimer.Stop();
            _automaticSyncTimer.Tick -= AutomaticSyncTimer_Tick;
            return StopCoreAsync(cancellationToken);
        }
    }

    private async Task StopWithoutThrowAsync()
    {
        try { await StopAsync(); }
        catch (Exception exception)
        {
            Debug.WriteLine(exception.GetType().FullName);
            _logger?.LogError(exception, "Application startup service failed while stopping.");
        }
    }

    private async Task StopCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _operations.StopAsync(cancellationToken);
        }
        finally
        {
            try
            {
                if (_ownerWindow is MainWindow mainWindow)
                {
                    await mainWindow.StopOperationalStatusRefreshAsync(cancellationToken);
                }
            }
            finally
            {
                await _reminderService.StopAsync(cancellationToken);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _automaticSyncTimer.Stop();
        _automaticSyncTimer.Tick -= AutomaticSyncTimer_Tick;
        _ = StopWithoutThrowAsync();
        // ReminderNotificationService is a DI-managed singleton and is disposed by the
        // service provider. Do not dispose it here as well; MainWindow may also have
        // already stopped it during an explicit tray exit.
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _operations.Dispose();
    }

    private void AutomaticSyncTimer_Tick(object? sender, EventArgs e)
    {
        if (_disposed || Interlocked.CompareExchange(ref _automaticSyncRunning, 1, 0) != 0)
        {
            return;
        }

        var task = _operations.TryStart(async token =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                await _viewModel.RunAutomaticSyncIfDueAsync();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.GetType().FullName);
                _logger?.LogError(ex, "Automatic Google calendar sync failed.");
            }
            finally
            {
                Volatile.Write(ref _automaticSyncRunning, 0);
            }
        });
        if (task is null)
        {
            Volatile.Write(ref _automaticSyncRunning, 0);
        }
    }
}
