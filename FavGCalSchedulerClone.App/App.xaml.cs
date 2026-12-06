using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using FavGCalSchedulerClone.App.Repositories;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace FavGCalSchedulerClone.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\FavGCalSchedulerClone.SingleInstance";
    private Mutex? _instanceMutex;
    private bool _ownsInstanceMutex;
    private SingleInstanceActivationServer? _activationServer;
    private Forms.NotifyIcon? _trayIcon;
    private DispatcherTimer? _trayDateTimer;
    private DateTime _trayIconDate;
    private bool _isExiting;
    private ServiceProvider? _serviceProvider;
    private CancellationTokenSource? _deactivationCancellation;
    private bool _startupInitializationCompleted;
    private Task? _startupInitializationTask;
    private bool _exitInProgress;
    private bool _forceExitWithPendingOperations;
    private IApplicationInteractionGuard? _interactionGuard;
    private IAppLogger? _logger;

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (!AcceptanceTestLaunchOptions.TryParse(e.Args, out var acceptanceOptions, out var acceptanceError))
        {
            base.OnStartup(e);
            MessageBox.Show(acceptanceError, "受入試験モードを開始できません", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
            return;
        }

        if (acceptanceOptions is not null)
        {
            try
            {
                AppPaths.ConfigureAcceptanceMode(acceptanceOptions);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                base.OnStartup(e);
                MessageBox.Show("受入試験用の一時データ領域を準備できません。", "受入試験モードを開始できません", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(-1);
                return;
            }
        }

        base.OnStartup(e);
        _instanceMutex = new Mutex(initiallyOwned: false, GetSingleInstanceMutexName());
        try
        {
            _ownsInstanceMutex = _instanceMutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // WaitOne grants ownership when the previous owner exited without releasing it.
            _ownsInstanceMutex = true;
        }

        if (!_ownsInstanceMutex)
        {
            var activated = false;
            try
            {
                activated = await SingleInstanceActivationClient.TryActivateAsync(
                    GetActivationPipeName(), TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Single-instance activation request failed: {ex.GetType().Name}");
            }
            if (!activated)
            {
                MessageBox.Show("FavGCalSchedulerClone は既に起動しています。既存ウィンドウへの表示要求に失敗しました。タスクバーまたは通知領域から開いてください。", "FavGCalSchedulerClone", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _serviceProvider = CreateServiceProvider();
        _interactionGuard = _serviceProvider.GetRequiredService<IApplicationInteractionGuard>();
        _logger = _serviceProvider.GetRequiredService<IAppLogger>();
        JapaneseHolidayService.LoadWithFallback(
            AppPaths.JapaneseHolidayDataPath,
            Path.Combine(AppContext.BaseDirectory, "Data", "JapaneseHolidays.csv"),
            _logger);
        CreateTrayIcon();

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        if (AppPaths.IsAcceptanceMode)
        {
            mainWindow.Title = "FavGCalSchedulerClone (受入試験)";
        }
        MainWindow = mainWindow;
        MainWindow.Show();
        _activationServer = new SingleInstanceActivationServer(
            GetActivationPipeName(),
            ActivateExistingWindowAsync,
            listenerFailure: exception => System.Diagnostics.Debug.WriteLine(
                $"Single-instance activation listener stopped: {exception.GetType().Name}"));
        try
        {
            _activationServer.Start();
        }
        catch (Exception ex)
        {
            // Activation is a convenience; a pipe ACL/runtime failure must not block the primary instance.
            System.Diagnostics.Debug.WriteLine($"Single-instance activation listener could not start: {ex.GetType().Name}");
            _activationServer = null;
        }
        Deactivated += App_Deactivated;
        _startupInitializationTask = CompleteStartupInitializationAsync(
            () => _serviceProvider.GetRequiredService<IApplicationStartupService>()
                .InitializeAsync(mainWindow, mainWindow.CreateReminderNotifier),
            _logger);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;
        _activationServer?.RequestStop();
        _deactivationCancellation?.Cancel();
        _serviceProvider?.GetService<MainViewModel>()?.CancelPendingSearch();
        _trayDateTimer?.Stop();
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Icon?.Dispose();
            _trayIcon.Dispose();
        }

        if (!_forceExitWithPendingOperations)
        {
            _serviceProvider?.Dispose();
        }
        _serviceProvider = null;
        if (_ownsInstanceMutex)
        {
            _instanceMutex?.ReleaseMutex();
        }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static string GetActivationPipeName()
    {
        var userIdentity = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        var sessionId = Process.GetCurrentProcess().SessionId;
        var instanceId = AppPaths.AcceptanceInstanceId;
        var identity = instanceId is null
            ? $"{userIdentity}|{sessionId}"
            : $"{userIdentity}|{sessionId}|acceptance:{instanceId.Value:N}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        return $"FavGCalSchedulerClone.Activation.{Convert.ToHexString(hash.AsSpan(0, 12))}";
    }

    private static string GetSingleInstanceMutexName() => AppPaths.AcceptanceInstanceId is { } instanceId
        ? $@"Local\FavGCalSchedulerClone.Acceptance.{instanceId:N}"
        : SingleInstanceMutexName;

    private async Task<bool> ActivateExistingWindowAsync(CancellationToken cancellationToken)
    {
        if (_isExiting || _exitInProgress || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return false;
        }

        try
        {
            return await Dispatcher.InvokeAsync(() =>
            {
                if (_isExiting || _exitInProgress || MainWindow is null)
                {
                    return false;
                }

                var window = MainWindow;
                if (!window.IsVisible) window.Show();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
                window.Topmost = true;
                window.Topmost = false;
                window.Focus();
                return true;
            }, DispatcherPriority.Normal, cancellationToken).Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private async void App_Deactivated(object? sender, EventArgs e)
    {
        _deactivationCancellation?.Cancel();
        var cancellation = _deactivationCancellation = new CancellationTokenSource();
        try
        {
            await Task.Delay(100, cancellation.Token);
            while (_interactionGuard?.IsReturnToTodaySuppressed == true && !_isExiting)
            {
                await Task.Delay(50, cancellation.Token);
            }
            if (ShouldSkipReturnToToday()
                || MainWindow?.DataContext is not MainViewModel viewModel
                || !viewModel.ReturnToTodayWhenDeactivated)
            {
                return;
            }
            await viewModel.ReturnSelectionToTodayAsync(cancellation.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            try { _logger?.LogError(ex, "Failed to return the calendar selection to today after application deactivation."); }
            catch (Exception loggingException)
            {
                System.Diagnostics.Debug.WriteLine($"Deactivation handler failed ({ex.GetType().Name}); logging failed ({loggingException.GetType().Name}).");
            }
        }
    }

    private bool ShouldSkipReturnToToday() =>
        _isExiting
        || !_startupInitializationCompleted
        || _interactionGuard?.IsReturnToTodaySuppressed != false
        || MainWindow?.IsEnabled == false
        || MainWindow?.DataContext is not MainViewModel
        || Windows.OfType<Window>().Any(window =>
            window.IsActive
            || (window.IsVisible && ReferenceEquals(window.Owner, MainWindow)));

    private async Task CompleteStartupInitializationAsync(Func<Task> initialize, IAppLogger logger)
    {
        while (!_isExiting)
        {
            _startupInitializationCompleted = await RunStartupInitializationAsync(initialize, logger);
            if (_startupInitializationCompleted || _isExiting) return;

            var retry = MessageBox.Show(
                MainWindow,
                "アプリの初期化に失敗しました。再試行しますか？\n「いいえ」を選ぶと安全な終了処理を行います。",
                "初期化の再試行",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.Yes);
            if (retry == MessageBoxResult.No)
            {
                ExitFromTray();
                return;
            }
        }
    }

    private static ServiceProvider CreateServiceProvider()
    {
        var services = new ServiceCollection();
        services.AddSingleton<CalendarRepository>();
        services.AddSingleton<IEventRepository>(provider => provider.GetRequiredService<CalendarRepository>());
        services.AddSingleton<ISettingsRepository>(provider => provider.GetRequiredService<CalendarRepository>());
        services.AddSingleton<ITagRepository>(provider => provider.GetRequiredService<CalendarRepository>());
        services.AddSingleton<ISyncStateRepository>(provider => provider.GetRequiredService<CalendarRepository>());
        services.AddSingleton<IReminderRepository>(provider => provider.GetRequiredService<CalendarRepository>());
        services.AddSingleton<GoogleCalendarSyncService>();
        services.AddSingleton<IGoogleCalendarApi>(_ => AppPaths.IsAcceptanceMode
            ? new AcceptanceReadOnlyGoogleCalendarApi(new GoogleCalendarApi())
            : new GoogleCalendarApi());
        services.AddSingleton<ReminderNotificationService>();
        services.AddSingleton<BackupService>();
        services.AddSingleton<CalendarCsvService>();
        services.AddSingleton<FavGCalSchedulerImportService>();
        services.AddSingleton<IAppLogger, FileAppLogger>();
        services.AddSingleton<IApplicationStartupService, ApplicationStartupService>();
        services.AddSingleton<IApplicationInteractionGuard, ApplicationInteractionGuard>();
        services.AddSingleton<MainViewModel>();
        services.AddTransient<MainWindow>();
        services.AddTransient<CalendarViewModel>();
        services.AddTransient<TodoViewModel>();
        services.AddTransient<ScheduleSummaryViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<SyncViewModel>();
        services.AddTransient<ReminderHistoryViewModel>();
        return services.BuildServiceProvider();
    }

    internal static async Task<bool> RunStartupInitializationAsync(Func<Task> initialize, IAppLogger logger)
    {
        try
        {
            await initialize();
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Application startup initialization failed.");
            return false;
        }
    }

    private void CreateTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("表示", null, (_, _) => ShowMainWindow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => ExitFromTray());

        _trayIcon = new Forms.NotifyIcon
        {
            ContextMenuStrip = menu,
            Text = "FavGCalSchedulerClone",
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowMainWindow();
        UpdateTrayDateIcon();

        _trayDateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _trayDateTimer.Tick += (_, _) =>
        {
            if (_trayIconDate != DateTime.Today)
            {
                UpdateTrayDateIcon();
            }
        };
        _trayDateTimer.Start();
    }

    private void ShowMainWindow()
    {
        if (MainWindow is not Window window)
        {
            return;
        }

        window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }

    private async void ExitFromTray()
    {
        if (_isExiting || _exitInProgress)
        {
            return;
        }

        if (MainWindow?.DataContext is MainViewModel { IsDatabaseMaintenanceInProgress: true })
        {
            MessageBox.Show(
                "データベースのメンテナンス処理中のため終了できません。処理完了後にもう一度終了してください。",
                "FavGCalSchedulerClone",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _exitInProgress = true;
        _isExiting = true;
        try
        {
            if (MainWindow is MainWindow mainWindow)
            {
                mainWindow.IsEnabled = false;
            }

            if (_serviceProvider is not null)
            {
                var startup = _serviceProvider.GetRequiredService<IApplicationStartupService>();
                var viewModel = _serviceProvider.GetRequiredService<MainViewModel>();
                using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                Task DrainAsync(CancellationToken token) => Task.WhenAll(
                    viewModel.StopAndDrainForShutdownAsync(token),
                    startup.StopAsync(token),
                    _activationServer?.StopAsync(token) ?? Task.CompletedTask);
                try
                {
                    await DrainAsync(shutdownTimeout.Token);
                }
                catch (OperationCanceledException) when (shutdownTimeout.IsCancellationRequested)
                {
                    _logger?.LogInfo("Application shutdown drain exceeded 15 seconds; awaiting an explicit user choice.");
                    var forceExit = MessageBox.Show(
                        "通知または同期処理がまだ完了していません。\n「はい」: 処理を中断して終了します（結果不明の同期は次回起動時に確認が必要です）。\n「いいえ」: 処理が終わるまで終了を待ちます。",
                        "終了処理が継続中です",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning,
                        MessageBoxResult.No);
                    if (forceExit == MessageBoxResult.Yes)
                    {
                        _forceExitWithPendingOperations = true;
                    }
                    else
                    {
                        await DrainAsync(CancellationToken.None);
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "A background operation failed while the application was draining for exit.");
                }

                if (!_forceExitWithPendingOperations && _startupInitializationTask is not null)
                {
                    await _startupInitializationTask;
                }

                if (!_forceExitWithPendingOperations && _startupInitializationCompleted)
                {
                    try
                    {
                        await viewModel.FlushDisplayMonthPersistenceAsync();
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogError(ex, "Failed to flush DisplayMonth before exit.");
                    }
                }

                if (MainWindow is MainWindow window)
                {
                    window.ExitFromTray();
                }

                var activationServer = _activationServer;
                _activationServer = null;
                if (activationServer is not null)
                {
                    try { await activationServer.DisposeAsync(); }
                    catch (Exception ex) { _logger?.LogError(ex, "Single-instance activation listener shutdown failed."); }
                }

                var provider = _serviceProvider;
                _serviceProvider = null;
                if (!_forceExitWithPendingOperations)
                {
                    try { await provider.DisposeAsync(); }
                    catch (Exception ex) { _logger?.LogError(ex, "Service provider asynchronous disposal failed during exit."); }
                }
            }

            Shutdown();
        }
        catch (Exception ex)
        {
            try { _logger?.LogError(ex, "Application exit drain failed."); }
            catch { }
            MessageBox.Show(
                AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.Shutdown),
                "終了処理",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            if (MainWindow is MainWindow mainWindow)
            {
                mainWindow.IsEnabled = true;
            }
            _isExiting = false;
            _exitInProgress = false;
        }
    }

    private void UpdateTrayDateIcon()
    {
        _trayIconDate = DateTime.Today;
        using var bitmap = new Drawing.Bitmap(32, 32);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            graphics.Clear(Drawing.Color.Transparent);
            using var background = new Drawing.SolidBrush(Drawing.Color.FromArgb(153, 27, 27));
            graphics.FillRoundedRectangle(background, new Drawing.Rectangle(0, 0, 32, 32), 3);
            var text = _trayIconDate.Day.ToString();
            using var format = new Drawing.StringFormat(Drawing.StringFormat.GenericTypographic)
            {
                Alignment = Drawing.StringAlignment.Center,
                LineAlignment = Drawing.StringAlignment.Center,
                FormatFlags = Drawing.StringFormatFlags.NoWrap
            };
            using var font = CreateLargestTrayDateFont(graphics, text, format);
            using var textBrush = new Drawing.SolidBrush(Drawing.Color.White);
            graphics.DrawString(text, font, textBrush, new Drawing.RectangleF(1, 0, 30, 32), format);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var icon = Drawing.Icon.FromHandle(handle);
            var replacement = (Drawing.Icon)icon.Clone();
            var previous = _trayIcon!.Icon;
            _trayIcon.Icon = replacement;
            previous?.Dispose();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static Drawing.Font CreateLargestTrayDateFont(
        Drawing.Graphics graphics,
        string text,
        Drawing.StringFormat format)
    {
        for (var size = 31; size >= 8; size--)
        {
            var font = new Drawing.Font("Segoe UI", size, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
            var measured = graphics.MeasureString(text, font, int.MaxValue, format);
            if (measured.Width <= 30 && measured.Height <= 30)
            {
                return font;
            }

            font.Dispose();
        }

        return new Drawing.Font("Segoe UI", 8, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}

internal static class DrawingExtensions
{
    public static void FillRoundedRectangle(this Drawing.Graphics graphics, Drawing.Brush brush, Drawing.Rectangle rectangle, int radius)
    {
        using var path = new Drawing.Drawing2D.GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(rectangle.Left, rectangle.Top, diameter, diameter, 180, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Top, diameter, diameter, 270, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rectangle.Left, rectangle.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        graphics.FillPath(brush, path);
    }
}
