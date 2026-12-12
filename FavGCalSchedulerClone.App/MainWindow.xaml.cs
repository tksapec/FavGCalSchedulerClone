using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.App.ViewModels;
using FavGCalSchedulerClone.Core.Services;
using FavGCalSchedulerClone.App.Views.Dialogs;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace FavGCalSchedulerClone.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly ReminderNotificationService _reminderService;
    private readonly IAppLogger? _logger;
    private readonly IApplicationInteractionGuard _applicationInteractionGuard;
    private readonly DispatcherTimer _operationalStatusTimer;
    private readonly DispatcherTimer _monthLaneCapacityTimer;
    private readonly DispatcherTimer _windowPlacementTimer;
    private int? _lastMeasuredMonthLaneCapacity;
    private bool _restoringWindowPlacement;
    private DateTime? _pendingSearchNavigationDate;
    private Task? _pendingSearchNavigationTask;
    private MediaPlayer? _previewSoundPlayer;
    private bool _exitRequested;
    private bool _rightPaneShown = true;
    private Task _operationalStatusRefreshTask = Task.CompletedTask;
    private bool _operationalStatusRefreshStopped;
    private Point? _dragStartPoint;
    private CalendarEventSegment? _dragSegment;
    private CalendarDay? _dragOverDay;
    private DialogUiFactory DialogUi => new(this, _viewModel.EventColorOptions, _viewModel.SideListFontSize);

    private void RightPaneToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _rightPaneShown = !_rightPaneShown;
        RightPaneColumn.Width = _rightPaneShown ? new GridLength(0.85, GridUnitType.Star) : new GridLength(0);
        RightPaneColumn.MinWidth = _rightPaneShown ? 250 : 0;
        RightPaneColumn.MaxWidth = _rightPaneShown ? 380 : double.PositiveInfinity;
        RightPaneSplitterColumn.Width = _rightPaneShown ? new GridLength(6) : new GridLength(0);
        RightPaneSplitter.Visibility = _rightPaneShown ? Visibility.Visible : Visibility.Collapsed;
        RightPaneBorder.Visibility = _rightPaneShown ? Visibility.Visible : Visibility.Collapsed;
        RightPaneToggleButton.Content = _rightPaneShown ? "予定/ToDoペインを隠す" : "予定/ToDoペインを表示";
        System.Windows.Automation.AutomationProperties.SetHelpText(RightPaneToggleButton, _rightPaneShown
            ? "選択日とToDoのペインを隠します。"
            : "選択日とToDoのペインを再表示します。");
    }

    public MainWindow(MainViewModel viewModel, ReminderNotificationService reminderService,
        IApplicationInteractionGuard applicationInteractionGuard, IAppLogger? logger = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _reminderService = reminderService;
        _logger = logger;
        _applicationInteractionGuard = applicationInteractionGuard;
        _operationalStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _operationalStatusTimer.Tick += OperationalStatusTimer_Tick;
        _monthLaneCapacityTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _monthLaneCapacityTimer.Tick += MonthLaneCapacityTimer_Tick;
        _windowPlacementTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _windowPlacementTimer.Tick += WindowPlacementTimer_Tick;
        SourceInitialized += MainWindow_SourceInitialized;
        LocationChanged += (_, _) => ScheduleWindowPlacementSave();
        StateChanged += (_, _) => ScheduleWindowPlacementSave();
        SizeChanged += MainWindow_SizeChanged;
        LayoutUpdated += MainWindow_LayoutUpdated;
        DataContext = _viewModel;
        _viewModel.SetGoogleCalendarBindingConfirmation(candidate => Task.FromResult(
            MessageBox.Show(
                this,
                $"このデータベースに保存されたGoogle同期データを、次のprimary calendarを持つ認証アカウントに紐付けます。\n\nprimary calendar: {candidate.Id}\nOAuth client ID: {candidate.OAuthClientId ?? "(確認できません)"}\n\nprimary calendar IDは現在の認証先を照合するためのガードで、Googleアカウントの不変IDではありません。以前に同期したアカウントと同じであることを確認してください。確認前の予定・ToDo・sync tokenは変更されません。\n\nこの対応を確認しますか？",
                "Googleアカウントの確認",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) == MessageBoxResult.Yes));
        _viewModel.SetLegacyCreateConfirmation(calendarEvent => Task.FromResult(
            MessageBox.Show(
                this,
                $"次のローカル予定をGoogleへ新規登録します。Google側に同じ予定が既にないことを確認してください。登録済みの可能性がある場合はキャンセルしてください。\n\n{calendarEvent.Title}\n{calendarEvent.Start:g}\nカレンダー: {calendarEvent.CalendarId}\n\n安定IDと照合用markerを使いますが、Google APIが重複を絶対に防ぐ保証はありません。明示的に新規登録しますか？",
                "旧予定を新規として登録",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) == MessageBoxResult.Yes));
        _viewModel.SetManualSyncPreviewConfirmation(preview => Task.FromResult(
            RunAsOwnedModal(() => SyncDialogs.ShowPreview(this, preview) == true)));
        _viewModel.SetWindowCommandHandlers(
            () => RunAsOwnedModalAsync(() => ShowScheduleDialogAsync(forceNew: true)),
            () => RunAsOwnedModalAsync(ShowTodoDialogAsync),
            () => RunAsOwnedModalAsync(BackupAllCalendarsAsync),
            () => RunAsOwnedModalAsync(RestoreAllCalendarsAsync),
            () => RunAsOwnedModalAsync(ShowFavGCalSchedulerImportDialogAsync),
            () => RunAsOwnedModalAsync(ImportCsvAsync),
            () => RunAsOwnedModalAsync(ExportCsvAsync),
            () => RunAsOwnedModalAsync(() => ShowEventListDialogAsync("スケジュール一覧", new EventListFilter(string.Empty, EventKindFilter.All, EventSearchRange.Year, _viewModel.CurrentMonth))),
            () => RunAsOwnedModalAsync(ShowSearchDialogAsync),
            () => RunAsOwnedModalAsync(ShowSyncDiagnosticsDialogAsync),
            () => RunAsOwnedModalAsync(ShowSettingsDialogAsync),
            () => RunAsOwnedModalAsync(ShowReminderHistoryDialogAsync),
            () =>
            {
                RunAsOwnedModal(() => AboutDialog.Show(this));
                return Task.CompletedTask;
            },
            () => RunAsOwnedModalAsync(ShowMonthJumpDialogAsync));
        CustomizeMainUi();
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ScheduleMonthLaneCapacityUpdate();
        ScheduleWindowPlacementSave();
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var placement = WindowPlacementService.TryLoad(AppPaths.WindowPlacementPath, _logger);
        if (placement is null)
        {
            return;
        }

        var normalized = WindowPlacementService.Normalize(
            placement,
            MinWidth,
            MinHeight,
            Forms.Screen.AllScreens
                .Select(screen => new Rect(screen.WorkingArea.Left, screen.WorkingArea.Top, screen.WorkingArea.Width, screen.WorkingArea.Height))
                .ToArray());
        _restoringWindowPlacement = true;
        try
        {
            Width = normalized.Width;
            Height = normalized.Height;
            Left = normalized.Left;
            Top = normalized.Top;
            if (normalized.IsMaximized)
            {
                WindowState = WindowState.Maximized;
            }
        }
        finally
        {
            _restoringWindowPlacement = false;
        }
    }

    private void ScheduleWindowPlacementSave()
    {
        if (_restoringWindowPlacement || WindowState == WindowState.Minimized)
        {
            return;
        }

        _windowPlacementTimer.Stop();
        _windowPlacementTimer.Start();
    }

    private void WindowPlacementTimer_Tick(object? sender, EventArgs e)
    {
        _windowPlacementTimer.Stop();
        SaveWindowPlacement();
    }

    private void SaveWindowPlacement()
    {
        if (WindowState == WindowState.Minimized)
        {
            return;
        }

        var bounds = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
        WindowPlacementService.Save(
            AppPaths.WindowPlacementPath,
            new WindowPlacement(
                Left: bounds.Left,
                Top: bounds.Top,
                Width: bounds.Width,
                Height: bounds.Height,
                IsMaximized: WindowState == WindowState.Maximized),
            _logger);
    }

    private void MainWindow_LayoutUpdated(object? sender, EventArgs e) => ScheduleMonthLaneCapacityUpdate();

    private void ScheduleMonthLaneCapacityUpdate()
    {
        if (!_viewModel.IsMonthView || DayList.ActualHeight <= 0)
        {
            return;
        }

        var capacity = CalculateMeasuredMonthLaneCapacity();
        if (_lastMeasuredMonthLaneCapacity == capacity)
        {
            _monthLaneCapacityTimer.Stop();
            return;
        }

        _monthLaneCapacityTimer.Stop();
        _monthLaneCapacityTimer.Start();
    }

    private void MonthLaneCapacityTimer_Tick(object? sender, EventArgs e)
    {
        _monthLaneCapacityTimer.Stop();
        if (!_viewModel.IsMonthView || DayList.ActualHeight <= 0)
        {
            return;
        }

        var capacity = CalculateMeasuredMonthLaneCapacity();
        if (_lastMeasuredMonthLaneCapacity == capacity)
        {
            return;
        }

        _lastMeasuredMonthLaneCapacity = capacity;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        if (_viewModel.UpdateMonthLaneCapacity(capacity))
        {
            _logger?.LogInfo($"Calendar month layout: lanes={capacity}, elapsed={stopwatch.ElapsedMilliseconds}ms");
        }
    }

    private int CalculateMeasuredMonthLaneCapacity() =>
        MonthLaneCapacityCalculator.Calculate(DayList.ActualHeight / 6, _viewModel.CalendarLabelFontSize);

    private void CustomizeMainUi()
    {
        CustomizeGoogleMenu();
        CustomizeStatusBar();
        CustomizeTodoTab();
    }

    private void CustomizeGoogleMenu()
    {
        if (FindMenuItemByCommand(this, _viewModel.SyncCommand) is not { Parent: { } parent, Item: { } syncItem, Index: var index })
        {
            return;
        }

        syncItem.Header = "今すぐ同期";
        parent.Items.Insert(index + 1, new MenuItem { Header = "未同期のみ同期", Command = _viewModel.SyncDirtyCommand });
        parent.Items.Insert(index + 2, new MenuItem { Header = "Google通知設定を再取得", Command = _viewModel.RefreshGoogleRemindersCommand });
    }

    private void CustomizeStatusBar()
    {
        var statusBar = FindLogicalChildren<StatusBar>(this).FirstOrDefault();
        if (statusBar is null)
        {
            return;
        }

        statusBar.Items.Add(new Separator());
        statusBar.Items.Add(CreateStatusButton(_viewModel.ShowSyncDiagnosticsCommand, nameof(MainViewModel.SyncStatusText), "#1E40AF"));
        statusBar.Items.Add(CreateStatusButton(_viewModel.ShowReminderHistoryCommand, nameof(MainViewModel.ReminderStatusText), "#166534"));
        var error = new TextBlock { Foreground = CreateBrush("#B91C1C"), FontWeight = FontWeights.SemiBold };
        error.SetBinding(TextBlock.TextProperty, new Binding(nameof(MainViewModel.LastErrorStatusText)));
        statusBar.Items.Add(new StatusBarItem { Content = error });
    }

    private static StatusBarItem CreateStatusButton(System.Windows.Input.ICommand command, string bindingPath, string foreground)
    {
        var button = new Button
        {
            Command = command,
            Padding = new Thickness(6, 1, 6, 1),
            MinWidth = 170,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = CreateBrush(foreground)
        };
        button.SetBinding(ContentControl.ContentProperty, new Binding(bindingPath));
        return new StatusBarItem { Content = button };
    }

    private void CustomizeTodoTab()
    {
        var todoGrid = FindLogicalChildren<DataGrid>(this)
            .FirstOrDefault(grid => grid.ItemsSource == _viewModel.TodoEvents);
        if (todoGrid?.Parent is not TabItem tab || tab.Content is not DataGrid)
        {
            return;
        }

        tab.Content = new DockPanel { LastChildFill = true };
        var panel = (DockPanel)tab.Content;
        Button CreateTodoLimitButton(string contentPath, string visibilityPath, System.Windows.Input.ICommand command)
        {
            var button = CreateSmallCommandButton(string.Empty, command, 112);
            button.SetBinding(ContentControl.ContentProperty, new Binding(contentPath));
            button.SetBinding(UIElement.VisibilityProperty, new Binding(visibilityPath)
            {
                Converter = new BooleanToVisibilityConverter()
            });
            return button;
        }

        var filterButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        filterButtons.Children.Add(CreateSmallCommandButton("すべて", _viewModel.ShowAllTodosCommand, 48));
        filterButtons.Children.Add(CreateSmallCommandButton("今日", _viewModel.ShowTodayTodosCommand, 44));
        filterButtons.Children.Add(CreateSmallCommandButton("期限切れ", _viewModel.ShowOverdueTodosCommand, 64));
        filterButtons.Children.Add(CreateSmallCommandButton("今週", _viewModel.ShowThisWeekTodosCommand, 44));
        filterButtons.Children.Add(CreateSmallCommandButton("高優先", _viewModel.ShowHighPriorityTodosCommand, 58));
        DockPanel.SetDock(filterButtons, Dock.Top);
        panel.Children.Add(filterButtons);

        var editButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var filterText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = CreateBrush("#475569"), Margin = new Thickness(0, 0, 8, 0) };
        filterText.SetBinding(TextBlock.TextProperty, new Binding(nameof(MainViewModel.TodoQuickFilterText)));
        editButtons.Children.Add(filterText);
        editButtons.Children.Add(CreateSmallCommandButton("+10%", _viewModel.IncreaseSelectedTodoProgressCommand, 50));
        editButtons.Children.Add(CreateSmallCommandButton("A", _viewModel.SetSelectedTodoPriorityACommand, 28));
        editButtons.Children.Add(CreateSmallCommandButton("B", _viewModel.SetSelectedTodoPriorityBCommand, 28));
        editButtons.Children.Add(CreateSmallCommandButton("C", _viewModel.SetSelectedTodoPriorityCCommand, 28));
        editButtons.Children.Add(CreateSmallCommandButton("完了", _viewModel.MarkSelectedTodoDoneCommand, 50));
        DockPanel.SetDock(editButtons, Dock.Top);
        panel.Children.Add(editButtons);

        var incompleteLimitPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var incompleteCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = CreateBrush("#475569"), Margin = new Thickness(0, 0, 8, 0) };
        incompleteCount.SetBinding(TextBlock.TextProperty, new Binding(nameof(MainViewModel.TodoEventsCountText)));
        incompleteLimitPanel.Children.Add(incompleteCount);
        var incompleteLimitButton = CreateTodoLimitButton(
            nameof(MainViewModel.TodoEventsLimitButtonText),
            nameof(MainViewModel.IsTodoEventsLimitControlVisible),
            _viewModel.ToggleIncompleteTodoListLimitCommand);
        incompleteLimitPanel.Children.Add(incompleteLimitButton);
        DockPanel.SetDock(incompleteLimitPanel, Dock.Top);
        panel.Children.Add(incompleteLimitPanel);
        panel.Children.Add(todoGrid);

        var completedGrid = FindLogicalChildren<DataGrid>(this)
            .FirstOrDefault(grid => grid.ItemsSource == _viewModel.CompletedTodoEvents);
        if (completedGrid?.Parent is TabItem completedTab && completedTab.Content is DataGrid)
        {
            var completedPanel = new DockPanel { LastChildFill = true };
            var completedLimitPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var completedCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = CreateBrush("#475569"), Margin = new Thickness(0, 0, 8, 0) };
            completedCount.SetBinding(TextBlock.TextProperty, new Binding(nameof(MainViewModel.CompletedTodoEventsCountText)));
            completedLimitPanel.Children.Add(completedCount);
            completedLimitPanel.Children.Add(CreateTodoLimitButton(
                nameof(MainViewModel.CompletedTodoEventsLimitButtonText),
                nameof(MainViewModel.IsCompletedTodoEventsLimitControlVisible),
                _viewModel.ToggleCompletedTodoListLimitCommand));
            DockPanel.SetDock(completedLimitPanel, Dock.Top);
            completedPanel.Children.Add(completedLimitPanel);
            completedPanel.Children.Add(completedGrid);
            completedTab.Content = completedPanel;
        }
    }

    private static Button CreateSmallCommandButton(string text, System.Windows.Input.ICommand command, double minWidth) =>
        new()
        {
            Content = text,
            Command = command,
            MinWidth = minWidth,
            Margin = new Thickness(0, 0, 4, 0),
            Padding = new Thickness(6, 1, 6, 1)
        };

    private static (ItemsControl Parent, MenuItem Item, int Index)? FindMenuItemByCommand(DependencyObject root, System.Windows.Input.ICommand command)
    {
        foreach (var parent in FindLogicalChildren<ItemsControl>(root))
        {
            if (FindMenuItemByCommand(parent, command) is { } match)
            {
                return match;
            }
        }

        return null;
    }

    private static (ItemsControl Parent, MenuItem Item, int Index)? FindMenuItemByCommand(ItemsControl parent, System.Windows.Input.ICommand command)
    {
        for (var index = 0; index < parent.Items.Count; index++)
        {
            if (parent.Items[index] is not MenuItem item)
            {
                continue;
            }

            if (ReferenceEquals(item.Command, command))
            {
                return (parent, item, index);
            }

            if (item.ItemsSource is not null)
            {
                continue;
            }

            if (FindMenuItemByCommand(item, command) is { } childMatch)
            {
                return childMatch;
            }
        }

        return null;
    }

    private static IEnumerable<T> FindLogicalChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindLogicalChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static Brush CreateBrush(string color) =>
        (Brush)(new BrushConverter().ConvertFromString(color) ?? Brushes.Transparent);

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_exitRequested)
        {
            SaveWindowPlacement();
            _operationalStatusTimer.Stop();
            _monthLaneCapacityTimer.Stop();
            _windowPlacementTimer.Stop();
            StopPreviewSound();
            return;
        }

        e.Cancel = true;
        NotifyFirstTrayClose();
        Hide();
    }

    public IReminderNotifier CreateReminderNotifier()
    {
        IReminderNotifier notifier = new CustomPopupReminderNotifier(
            this);
        return _viewModel.EnableReminderSound
            ? new SoundReminderNotifier(notifier, _viewModel.ReminderSoundFilePath, _viewModel.ReminderSoundVolume)
            : notifier;
    }

    public void StartOperationalStatusRefresh()
    {
        _operationalStatusRefreshStopped = false;
        _operationalStatusTimer.Start();
        QueueOperationalStatusRefresh();
    }

    public async Task StopOperationalStatusRefreshAsync(CancellationToken cancellationToken = default)
    {
        _operationalStatusRefreshStopped = true;
        _operationalStatusTimer.Stop();
        await _operationalStatusRefreshTask.WaitAsync(cancellationToken);
    }

    private void OperationalStatusTimer_Tick(object? sender, EventArgs e) => QueueOperationalStatusRefresh();

    private void QueueOperationalStatusRefresh()
    {
        if (_operationalStatusRefreshStopped || !_operationalStatusRefreshTask.IsCompleted) return;
        _operationalStatusRefreshTask = RefreshOperationalStatusAsync();
    }

    private async Task RefreshOperationalStatusAsync()
    {
        try
        {
            await _viewModel.RefreshOperationalStatusAsync(await _reminderService.LoadDiagnosticsAsync());
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex.GetType().FullName);
            _logger?.LogError(ex, "Operational status refresh failed.");
        }
    }

    private async Task RunUiActionAsync(Func<Task> action, string context)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, context);
            var safeMessage = AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.General);
            _viewModel.Status = safeMessage;
            RunAsOwnedModal(() => MessageBox.Show(this, safeMessage, "エラー", MessageBoxButton.OK, MessageBoxImage.Error));
            System.Diagnostics.Debug.WriteLine($"{context}: {ex.GetType().FullName}");
        }
    }

    private IReminderNotifier CreateReminderNotifier(ReminderTestSettings settings)
    {
        IReminderNotifier notifier = new CustomPopupReminderNotifier(
            this);
        return settings.EnableReminderSound
            ? new SoundReminderNotifier(notifier, settings.ReminderSoundFilePath, settings.ReminderSoundVolume)
            : notifier;
    }

    private async void DayList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
            if (IsEventSegmentSource(e.OriginalSource))
            {
                e.Handled = true;
                return;
            }

            _viewModel.SelectedEvent = null;
            await ShowScheduleDialogAsync();
        }, nameof(DayList_MouseDoubleClick));
    }

    private void DayCell_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CalendarDay day })
        {
            _viewModel.SelectedDay = day;
            _viewModel.SelectedEvent = null;
        }
    }

    private void DayCell_MouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CalendarDay day } element)
        {
            return;
        }

        _viewModel.SelectedDay = day;
        _viewModel.SelectedEvent = null;
        e.Handled = true;
        ShowCalendarContextMenu(element);
    }

    private async void EventBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
            if (sender is not FrameworkElement { DataContext: CalendarEvent calendarEvent })
            {
                return;
            }

            _viewModel.SelectEvent(calendarEvent);
            e.Handled = true;

            if (e.ClickCount >= 2)
            {
                await OpenSelectedEventEditorAsync();
            }
        }, nameof(EventBar_MouseLeftButtonDown));
    }

    private void EventBar_MouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CalendarEvent calendarEvent } element)
        {
            return;
        }

        _viewModel.SelectEvent(calendarEvent);
        e.Handled = true;
        ShowCalendarContextMenu(element);
    }

    private async void EventSegment_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
            if (sender is not FrameworkElement { DataContext: CalendarEventSegment { Event: not null } segment })
            {
                return;
            }

            if (e.ClickCount >= 2)
            {
                _dragStartPoint = null;
                _dragSegment = null;
                _viewModel.SelectEventSegment(segment);
                e.Handled = true;
                await OpenSelectedEventEditorAsync();
                return;
            }

            _dragStartPoint = e.GetPosition(this);
            _dragSegment = segment;
        }, nameof(EventSegment_PreviewMouseLeftButtonDown));
    }

    private void EventSegment_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is not FrameworkElement element
            || _dragStartPoint is not Point startPoint
            || _dragSegment is not { Event: not null } segment
            || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
        {
            return;
        }

        var position = e.GetPosition(this);
        if (Math.Abs(position.X - startPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(position.Y - startPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _dragStartPoint = null;
        _dragSegment = null;
        _viewModel.SelectEventSegment(segment);
        using (_applicationInteractionGuard.EnterDragOperation())
        {
            DragDrop.DoDragDrop(element, segment, DragDropEffects.Move);
        }
        ClearDragTarget();
    }

    private void EventSegment_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CalendarEventSegment { Event: not null } segment }
            || e.ClickCount >= 2)
        {
            return;
        }

        _viewModel.SelectEventSegment(segment);
        e.Handled = true;
    }

    private void EventSegment_MouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CalendarEventSegment { Event: not null } segment } element)
        {
            return;
        }

        _viewModel.SelectEventSegment(segment);
        e.Handled = true;
        ShowCalendarContextMenu(element);
    }

    private void DayCell_DragOver(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CalendarDay day }
            && e.Data.GetDataPresent(typeof(CalendarEventSegment))
            && e.Data.GetData(typeof(CalendarEventSegment)) is CalendarEventSegment segment
            && segment.Event is not null
            && day.Date.Date != segment.Date.Date)
        {
            SetDragTarget(day);
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            ClearDragTarget();
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void DayCell_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CalendarDay day } && ReferenceEquals(_dragOverDay, day))
        {
            ClearDragTarget();
        }
    }

    private async void DayCell_Drop(object sender, DragEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
            using var interaction = _applicationInteractionGuard.EnterDragOperation();
            e.Handled = true;
            if (sender is not FrameworkElement { DataContext: CalendarDay targetDay }
                || e.Data.GetData(typeof(CalendarEventSegment)) is not CalendarEventSegment { Event: not null } segment
                || targetDay.Date.Date == segment.Date.Date)
            {
                ClearDragTarget();
                return;
            }

            ClearDragTarget();
            RecurrenceEditScope? recurrenceScope = null;
            if (segment.Event.IsRecurringSeriesItem)
            {
                recurrenceScope = PromptRecurrenceScope(false);
                if (recurrenceScope is null)
                {
                    return;
                }
            }

            var request = new EventMoveConfirmationRequest(
                segment.Event.Title, segment.Event.IsTodoLike, segment.Event.IsAllDay,
                segment.Event.Start, segment.Event.End, segment.Date, targetDay.Date, recurrenceScope);
            if (!ConfirmEventMove(request))
            {
                return;
            }
            await _viewModel.MoveEventAsync(segment.Event, segment.Date, targetDay.Date, recurrenceScope);
        }, nameof(DayCell_Drop));
    }

    private bool ConfirmEventMove(EventMoveConfirmationRequest request) => RunAsOwnedModal(() =>
        MessageBox.Show(this, EventMoveConfirmationFormatter.Format(request), "移動の確認",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);

    private void SetDragTarget(CalendarDay day)
    {
        if (ReferenceEquals(_dragOverDay, day))
        {
            return;
        }

        ClearDragTarget();
        _dragOverDay = day;
        day.IsDropTarget = true;
    }

    private void ClearDragTarget()
    {
        if (_dragOverDay is null)
        {
            return;
        }

        _dragOverDay.IsDropTarget = false;
        _dragOverDay = null;
    }

    private static bool IsEventSegmentSource(object? source)
    {
        if (source is not DependencyObject dependencyObject)
        {
            return false;
        }

        var current = dependencyObject;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: CalendarEventSegment { Event: not null } })
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void ShowCalendarContextMenu(FrameworkElement placementTarget)
    {
        var menu = new ContextMenu { PlacementTarget = placementTarget };

        var addSchedule = new MenuItem { Header = "スケジュールの追加" };
        addSchedule.Click += async (_, _) => await RunUiActionAsync(() => ShowScheduleDialogAsync(forceNew: true), "ContextMenu.AddSchedule");
        menu.Items.Add(addSchedule);

        var addTodo = new MenuItem { Header = "ToDoの追加" };
        addTodo.Click += async (_, _) => await RunUiActionAsync(ShowTodoDialogAsync, "ContextMenu.AddTodo");
        menu.Items.Add(addTodo);

        menu.Items.Add(new Separator());

        var edit = new MenuItem { Header = "編集", IsEnabled = _viewModel.SelectedEvent is not null };
        edit.Click += async (_, _) =>
        {
            await RunUiActionAsync(async () =>
            {
                if (_viewModel.SelectedEvent?.IsTodoLike == true)
                {
                    await ShowSelectedTodoDialogAsync();
                    return;
                }

                await OpenSelectedEventEditorAsync();
            }, "ContextMenu.Edit");
        };
        menu.Items.Add(edit);

        var delete = new MenuItem { Header = "削除", IsEnabled = _viewModel.SelectedEvent is not null };
        delete.Click += async (_, _) => await RunUiActionAsync(DeleteSelectedEventWithOptionalConfirmationAsync, "ContextMenu.Delete");
        menu.Items.Add(delete);

        var copy = new MenuItem { Header = "コピー", IsEnabled = _viewModel.SelectedEvent is not null };
        copy.Click += (_, _) => _viewModel.CopySelectedEventLabel();
        menu.Items.Add(copy);

        var cut = new MenuItem { Header = "切り取り", IsEnabled = _viewModel.CanCutSelectedEventLabel };
        cut.Click += (_, _) => _viewModel.CutSelectedEventLabel();
        menu.Items.Add(cut);

        var paste = new MenuItem { Header = "貼付", IsEnabled = _viewModel.CanPasteEventLabel };
        paste.Click += async (_, _) => await RunUiActionAsync(
            async () => await _viewModel.PasteEventLabelAsync(_viewModel.SelectedDay?.Date ?? _viewModel.SelectedEvent?.Start.Date ?? DateTime.Today),
            "ContextMenu.Paste");
        menu.Items.Add(paste);

        var completeTodo = new MenuItem
        {
            Header = "ToDoを完了にする",
            IsEnabled = _viewModel.SelectedEvent?.IsTodoLike == true && !_viewModel.SelectedEvent.IsTodoDone
        };
        completeTodo.Click += async (_, _) =>
        {
            await RunUiActionAsync(async () =>
            {
                if (_viewModel.SelectedEvent?.IsTodoLike == true)
                {
                    await _viewModel.MarkTodoDoneAsync(_viewModel.SelectedEvent);
                }
            }, "ContextMenu.CompleteTodo");
        };
        menu.Items.Add(completeTodo);

        menu.Items.Add(new Separator());

        var list = new MenuItem { Header = "スケジュール一覧" };
        list.Click += async (_, _) => await RunUiActionAsync(
            async () => await ShowEventListDialogAsync("スケジュール一覧", new EventListFilter(string.Empty, EventKindFilter.All, EventSearchRange.Year, _viewModel.CurrentMonth)),
            "ContextMenu.List");
        menu.Items.Add(list);

        var dayList = new MenuItem { Header = "選択日の予定一覧", IsEnabled = _viewModel.SelectedDay is not null };
        dayList.Click += async (_, _) =>
        {
            await RunUiActionAsync(async () =>
            {
            if (_viewModel.SelectedDay is { } selectedDay)
            {
                await ShowEventListDialogAsync(
                    $"{selectedDay.Date:yyyy/MM/dd} の予定",
                    new EventListFilter(
                        string.Empty,
                        EventKindFilter.All,
                        EventSearchRange.Custom,
                        selectedDay.Date,
                        StartDate: selectedDay.Date,
                        EndDate: selectedDay.Date));
            }
            }, "ContextMenu.DayList");
        };
        menu.Items.Add(dayList);

        menu.IsOpen = true;
    }

    private async void AddScheduleMenu_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(() => ShowScheduleDialogAsync(forceNew: true), nameof(AddScheduleMenu_Click));
    }

    private async void AddTodoMenu_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(ShowTodoDialogAsync, nameof(AddTodoMenu_Click));
    }

    private async Task BackupAllCalendarsAsync()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "FavGCalSchedulerClone backup (*.zip)|*.zip|All files (*.*)|*.*",
            FileName = _viewModel.DefaultBackupFileName,
            Title = "バックアップ先を選択"
        };

        if (!RunAsOwnedModal(() => dialog.ShowDialog(this) == true))
        {
            return;
        }

        var backupWarning = MessageBox.Show(
            this,
            "バックアップZIPには予定、ToDo、設定などが含まれ、ファイル自体は暗号化されません。信頼できる保存先を選び、共有・持ち出し時はファイルを保護してください。続行しますか。",
            "バックアップの保護について",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (backupWarning != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var result = await _viewModel.BackupAllCalendarsAsync(dialog.FileName);
            MessageBox.Show(this, $"バックアップを作成しました。\n\n{result.BackupPath}", "バックアップ完了", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.Backup), "バックアップ失敗", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RestoreAllCalendarsAsync()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "FavGCalSchedulerClone backup (*.zip)|*.zip|All files (*.*)|*.*",
            Title = "リストアするバックアップを選択"
        };

        if (!RunAsOwnedModal(() => dialog.ShowDialog(this) == true))
        {
            return;
        }

        var confirm = MessageBox.Show(
            this,
            "現在の calendar.db を退避してから、バックアップ内容で上書きします。続行しますか。",
            "リストア確認",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var result = await _viewModel.RestoreAllCalendarsAsync(dialog.FileName);
            var previousDatabase = string.IsNullOrWhiteSpace(result.PreviousDatabaseBackupPath)
                ? string.Empty
                : $"\n\n退避したDB:\n{result.PreviousDatabaseBackupPath}";
            MessageBox.Show(this, $"リストアが完了しました。{previousDatabase}", "リストア完了", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            if (_viewModel.IsDatabaseRestartRequired)
            {
                MessageBox.Show(
                    AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.Restore),
                    "リストア後の再起動が必要",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            MessageBox.Show(this, AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.Restore), "リストア失敗", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task ImportCsvAsync()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "CSV (*.csv)|*.csv|All files (*.*)|*.*",
            Title = "インポートするCSVを選択"
        };

        if (!RunAsOwnedModal(() => dialog.ShowDialog(this) == true))
        {
            return;
        }

        try
        {
            var preview = await _viewModel.PreviewCsvImportAsync(dialog.FileName);
            if (preview.ValidEventCount == 0)
            {
                MessageBox.Show(this,
                    $"有効な予定・ToDoはありません。不正行: {preview.Errors.Count} 件\n\n{FormatImportErrors(preview.Errors)}",
                    "CSV取込プレビュー", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var approveRows = false;
            if (preview.Errors.Count > 0)
            {
                var rowChoice = MessageBox.Show(this,
                    $"有効な行: {preview.ValidEventCount} 件\n不正な行: {preview.Errors.Count} 件\n\n{FormatImportErrors(preview.Errors)}\n\n[はい] 有効な行だけを取り込む\n[いいえ] 取り込まない",
                    "CSV取込内容の確認", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
                if (rowChoice != MessageBoxResult.Yes) return;
                approveRows = true;
            }
            else if (MessageBox.Show(this,
                $"有効な行 {preview.ValidEventCount} 件を取り込みますか？",
                "CSV取込内容の確認", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            var calendarCount = preview.TargetCalendarCount;
            var calendarTargets = string.Join(Environment.NewLine, preview.TargetCalendarIds.Select(id =>
            {
                var calendar = _viewModel.AvailableCalendars.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
                var safeId = System.Text.Json.JsonSerializer.Serialize(id);
                return calendar is null
                    ? $"・{safeId} (アプリ設定に未登録)"
                    : $"・{System.Text.Json.JsonSerializer.Serialize(calendar.Summary)} ({safeId})";
            }));
            var importChoice = MessageBox.Show(this,
                $"{preview.ValidEventCount} 件を {calendarCount} 個のカレンダーに取り込みます。対象:\n{calendarTargets}\n\n"
                + "CSVにはGoogle予定IDが含まれないため、Google登録を選ぶと各行は新しいGoogle予定になります。\n\n"
                + "[はい] ローカルへ保存し、次回Google同期時の新規登録intentを作成\n"
                + "[いいえ] このPCへローカルのみ保存\n[キャンセル] 取り込みを中止",
                "保存先と同期の確認", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (importChoice == MessageBoxResult.Cancel) return;
            var createGoogleEvents = importChoice == MessageBoxResult.Yes;

            var result = await _viewModel.ConfirmCsvImportAsync(
                preview,
                importValidRows: approveRows,
                markImportedDirty: createGoogleEvents,
                createNewGoogleEvents: createGoogleEvents);
            var postCommitWarning = string.IsNullOrWhiteSpace(result.PostCommitWarning)
                ? ""
                : $"\n\n{result.PostCommitWarning}";
            var hasPostCommitWarning = result.PostCommitWarning is not null;
            if (result.Errors.Count == 0)
            {
                MessageBox.Show(this, $"{result.Events.Count} 件を取り込みました。{postCommitWarning}", "インポート完了",
                    MessageBoxButton.OK, hasPostCommitWarning ? MessageBoxImage.Warning : MessageBoxImage.Information);
                return;
            }

            MessageBox.Show(
                this,
                $"{result.Events.Count} 件を取り込みました。\n\nエラーがある行:\n{FormatImportErrors(result.Errors)}{postCommitWarning}",
                "インポート完了",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.Import), "インポート失敗", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ImportFavGCalSchedulerMenu_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(ShowFavGCalSchedulerImportDialogAsync, nameof(ImportFavGCalSchedulerMenu_Click));
    }

    private async Task ExportCsvAsync()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv|All files (*.*)|*.*",
            FileName = $"FavGCalSchedulerClone-{_viewModel.CurrentMonth.Year}.csv",
            Title = "エクスポート先を選択"
        };

        if (!RunAsOwnedModal(() => dialog.ShowDialog(this) == true))
        {
            return;
        }

        try
        {
            var result = await _viewModel.ExportCurrentYearCsvAsync(dialog.FileName);
            MessageBox.Show(this, $"{result.ExportedCount} 件をCSVへ出力しました。\n\n{result.CsvPath}", "エクスポート完了", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.Export), "エクスポート失敗", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ScheduleListMenu_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
        await ShowEventListDialogAsync("スケジュール一覧", new EventListFilter(string.Empty, EventKindFilter.All, EventSearchRange.Year, _viewModel.CurrentMonth));
        }, nameof(ScheduleListMenu_Click));
    }

    private async void SearchMenu_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(ShowSearchDialogAsync, nameof(SearchMenu_Click));
    }

    private async void SettingsMenu_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
            await ShowSettingsDialogAsync();
        }, nameof(SettingsMenu_Click));
    }

    private async void ReminderHistoryMenu_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(ShowReminderHistoryDialogAsync, nameof(ReminderHistoryMenu_Click));
    }

    private async void SyncMenu_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
        try
        {
            var result = await _viewModel.SynchronizeManuallyWithPreviewAsync();
            if (result is not null)
            {
                var completionWarning = _viewModel.SyncPostCompletionWarningText;
                var hasCompletionWarning = !string.IsNullOrWhiteSpace(completionWarning);
                MessageBox.Show(
                    this,
                    $"{(hasCompletionWarning ? completionWarning : "同期が完了しました。")}\n\n送信: {result.Pushed} 件\n取得: {result.Pulled} 件\nスキップ: {result.Skipped} 件\n競合: {result.Conflicts} 件\n失敗: {result.Failed} 件",
                    hasCompletionWarning ? "Google同期（警告）" : "Google同期",
                    MessageBoxButton.OK,
                    !hasCompletionWarning && result.Failed == 0 && result.Conflicts == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.GoogleWrite), "Google同期エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        }, nameof(SyncMenu_Click));
    }

    private async void SyncDiagnosticsMenu_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(ShowSyncDiagnosticsDialogAsync, nameof(SyncDiagnosticsMenu_Click));
    }

    private async void DeleteEventButton_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(DeleteSelectedEventWithOptionalConfirmationAsync, nameof(DeleteEventButton_Click));
    }

    private async void SelectedDayEventsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
        var calendarEvent = DataGridDoubleClickHelper.GetEditableRowItem<CalendarEvent>(e.OriginalSource);
        if (calendarEvent is null)
        {
            return;
        }

        await OpenGridEventEditorAsync(calendarEvent);
        }, nameof(SelectedDayEventsGrid_MouseDoubleClick));
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.F && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            SearchTextBox.Focus();
            SearchTextBox.SelectAll();
            e.Handled = true;
        }
    }

    private async void SearchTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
        {
            return;
        }

        e.Handled = true;
        await RunUiActionAsync(_viewModel.RunCurrentYearSearchAsync, nameof(SearchTextBox_KeyDown));
    }

    private async void SearchResultsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var calendarEvent = DataGridDoubleClickHelper.GetEditableRowItem<CalendarEvent>(e.OriginalSource);
        if (calendarEvent is not null)
        {
            await OpenSearchResultEditorAsync(calendarEvent);
        }
    }

    private async void SearchResultsGrid_PreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var calendarEvent = DataGridDoubleClickHelper.GetEditableRowItem<CalendarEvent>(e.OriginalSource);
        if (calendarEvent is null)
        {
            return;
        }

        var targetDate = calendarEvent.Start.Date;
        await RunUiActionAsync(
            () => NavigateToSearchResultDateAsync(targetDate),
            nameof(SearchResultsGrid_PreviewMouseLeftButtonUp));
    }

    private async Task NavigateToSearchResultDateAsync(DateTime targetDate)
    {
        if (_pendingSearchNavigationDate == targetDate && _pendingSearchNavigationTask is { } pendingNavigation)
        {
            await pendingNavigation;
            return;
        }

        if (_viewModel.CurrentMonth.Year == targetDate.Year
            && _viewModel.CurrentMonth.Month == targetDate.Month
            && _viewModel.IsCalendarMonthCached(targetDate)
            && _viewModel.CalendarDays.FirstOrDefault(day => day.Date.Date == targetDate) is { } cachedDay)
        {
            _viewModel.SelectedDay = cachedDay;
            return;
        }

        _pendingSearchNavigationDate = targetDate;
        var navigationTask = _viewModel.NavigateToDateAsync(targetDate);
        _pendingSearchNavigationTask = navigationTask;
        try
        {
            await navigationTask;
        }
        finally
        {
            if (ReferenceEquals(_pendingSearchNavigationTask, navigationTask))
            {
                _pendingSearchNavigationTask = null;
                _pendingSearchNavigationDate = null;
            }
        }
    }

    private async void SearchResultsGrid_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter || sender is not DataGrid { SelectedItem: CalendarEvent calendarEvent })
        {
            return;
        }

        e.Handled = true;
        await OpenSearchResultEditorAsync(calendarEvent);
    }

    private async Task OpenSearchResultEditorAsync(CalendarEvent calendarEvent)
    {
        await RunUiActionAsync(async () =>
        {
            await NavigateToSearchResultDateAsync(calendarEvent.Start.Date);
            await OpenGridEventEditorAsync(calendarEvent, calendarDateAlreadyNavigated: true);
            await _viewModel.RefreshCurrentYearSearchAsync();
        }, nameof(OpenSearchResultEditorAsync));
    }

    private void SidePanelEventsGrid_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || DataGridDoubleClickHelper.IsChromeTarget(e.OriginalSource))
        {
            return;
        }

        var calendarEvent = DataGridDoubleClickHelper.GetEditableRowItem<CalendarEvent>(e.OriginalSource);
        if (calendarEvent is null)
        {
            _viewModel.SelectedEvent = null;
        }
        else
        {
            _viewModel.SelectEvent(calendarEvent, selectEventDay: false);
        }

        e.Handled = true;
        ShowCalendarContextMenu(element);
    }

    private async void TodoEventsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
        var calendarEvent = DataGridDoubleClickHelper.GetEditableRowItem<CalendarEvent>(e.OriginalSource);
        if (calendarEvent?.IsTodoLike != true)
        {
            return;
        }

        await OpenGridEventEditorAsync(calendarEvent);
        }, nameof(TodoEventsGrid_MouseDoubleClick));
    }

    private async void TodoDoneButton_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
        if (sender is not FrameworkElement { DataContext: CalendarEvent calendarEvent })
        {
            return;
        }

        e.Handled = true;
        _viewModel.SelectEvent(calendarEvent);
        await _viewModel.MarkTodoDoneAsync(calendarEvent);
        }, nameof(TodoDoneButton_Click));
    }

    private async Task OpenSelectedEventEditorAsync()
    {
        if (_viewModel.SelectedEvent is null)
        {
            return;
        }

        var calendarEvent = _viewModel.SelectedEvent;
        if (calendarEvent.IsTodoLike)
        {
            await ShowSelectedTodoDialogAsync();
            return;
        }

        await _viewModel.NavigateToDateAsync(calendarEvent.Start.Date);
        _viewModel.SelectEvent(calendarEvent);
        await ShowScheduleDialogAsync();
    }

    private async Task OpenCalendarEventEditorAsync(CalendarEvent calendarEvent, bool calendarDateAlreadyNavigated = false)
    {
        if (!calendarDateAlreadyNavigated)
        {
            await _viewModel.NavigateToDateAsync(calendarEvent.Start.Date);
        }
        _viewModel.SelectEvent(calendarEvent);
        await ShowScheduleDialogAsync();
    }

    private async Task OpenGridEventEditorAsync(CalendarEvent calendarEvent, bool calendarDateAlreadyNavigated = false)
    {
        try
        {
            if (calendarEvent.IsTodoLike)
            {
                _viewModel.SelectEvent(calendarEvent, selectEventDay: false);
                await ShowSelectedTodoDialogAsync(calendarEvent);
                return;
            }

            await OpenCalendarEventEditorAsync(calendarEvent, calendarDateAlreadyNavigated);
        }
        catch (Exception ex)
        {
            var safeMessage = AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.Editor);
            _viewModel.Status = safeMessage;
            MessageBox.Show(this, safeMessage, "編集エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void CalendarSelectionMenu_Checked(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(async () => await ApplyCalendarSelectionFromMenuAsync(e), nameof(CalendarSelectionMenu_Checked));
    }

    private async void CalendarSelectionMenu_Unchecked(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(async () => await ApplyCalendarSelectionFromMenuAsync(e), nameof(CalendarSelectionMenu_Unchecked));
    }

    private async Task ApplyCalendarSelectionFromMenuAsync(RoutedEventArgs e)
    {
        try
        {
            await _viewModel.ApplyCalendarSelectionAsync();
        }
        catch (Exception ex)
        {
            e.Handled = true;
            var safeMessage = AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.CalendarSelection);
            _viewModel.Status = safeMessage;
            MessageBox.Show(this, safeMessage, "表示カレンダー変更エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void AboutMenu_Click(object sender, RoutedEventArgs e)
    {
        AboutDialog.Show(this);
    }

    internal void ExitFromTray()
    {
        _exitRequested = true;
        Close();
    }

    private async Task ShowScheduleDialogAsync(bool forceNew = false)
    {
        var date = _viewModel.SelectedDay?.Date ?? DateTime.Today;
        var editingEvent = forceNew ? null : _viewModel.SelectedEvent;
        if (editingEvent is null)
        {
            _viewModel.BeginNewEvent(date);
        }

        var scheduleCalendarId = editingEvent is not null && !string.IsNullOrWhiteSpace(editingEvent.CalendarId)
            ? editingEvent.CalendarId
            : _viewModel.ResolveScheduleEditorCalendarId(editingEvent);
        var scheduleCalendarOptions = _viewModel.CreateScheduleEditorCalendarOptions(editingEvent, scheduleCalendarId);

        var result = ScheduleEditorDialog.Show(
            DialogUi,
            new ScheduleEditorRequest(
                editingEvent is null,
                editingEvent?.Start.Date ?? _viewModel.StartDate,
                editingEvent is null ? _viewModel.EndDate : (editingEvent.IsAllDay ? editingEvent.End.Date.AddDays(-1) : editingEvent.End.Date),
                editingEvent?.Start.ToString("HH:mm") ?? _viewModel.StartTime,
                editingEvent?.End.ToString("HH:mm") ?? _viewModel.EndTime,
                editingEvent?.IsAllDay ?? false,
                editingEvent?.ReminderMinutesBeforeStart ?? _viewModel.DefaultScheduleReminderMinutes,
                editingEvent?.IsAppReminderEnabled ?? _viewModel.IsAppReminderEnabled,
                editingEvent?.IsGoogleEmailReminderEnabled ?? _viewModel.IsGoogleEmailReminderEnabled,
                editingEvent?.Location ?? _viewModel.Location,
                scheduleCalendarId,
                editingEvent?.ColorId,
                editingEvent?.Title ?? _viewModel.Title,
                editingEvent?.Description ?? string.Empty,
                await _viewModel.LoadScheduleLocationHistoryAsync(),
                await _viewModel.LoadScheduleTitleHistoryAsync(),
                scheduleCalendarOptions,
                _viewModel.ReminderOptions,
                GoogleReminderDisplayFormatter.FormatEmailReminderText(editingEvent?.GoogleReminderMetadata),
                editingEvent?.EffectiveAppReminderMinutesBeforeStart ?? _viewModel.AppReminderMinutesBeforeStart,
                editingEvent?.EffectiveGoogleEmailReminderMinutesBeforeStart ?? _viewModel.GoogleEmailReminderMinutesBeforeStart,
                editingEvent?.StartTimeZoneId ?? GoogleCalendarTimeZone.LocalIanaId,
                editingEvent?.EndTimeZoneId ?? editingEvent?.StartTimeZoneId ?? GoogleCalendarTimeZone.LocalIanaId,
                editingEvent?.Start.Offset,
                editingEvent?.End.Offset),
            () =>
            {
                if (!_viewModel.HideMainWindowWhileEditingSchedule)
                {
                    return false;
                }

                Hide();
                return true;
            },
            () =>
            {
                Show();
                Activate();
            });
        if (result is null)
        {
            return;
        }

        _viewModel.EditorCalendarId = result.CalendarId;
        _viewModel.EditorColorId = result.ColorId;
        _viewModel.StartDate = result.StartDate;
        _viewModel.EndDate = result.EndDate;
        _viewModel.StartTime = result.StartTime;
        _viewModel.EndTime = result.EndTime;
        _viewModel.EditorStartOffsetChoice = result.StartOffset;
        _viewModel.EditorEndOffsetChoice = result.EndOffset;
        _viewModel.IsAllDay = result.IsAllDay;
        _viewModel.ReminderMinutesBeforeStart = result.ReminderMinutesBeforeStart;
        _viewModel.AppReminderMinutesBeforeStart = result.AppReminderMinutesBeforeStart ?? [];
        _viewModel.GoogleEmailReminderMinutesBeforeStart = result.GoogleEmailReminderMinutesBeforeStart ?? [];
        _viewModel.IsAppReminderEnabled = result.IsAppReminderEnabled;
        _viewModel.IsGoogleEmailReminderEnabled = result.IsGoogleEmailReminderEnabled;
        _viewModel.Location = result.Location;
        _viewModel.Title = result.Title;
        _viewModel.Description = result.Description;
        RecurrenceEditScope? recurrenceScope = null;
        if (editingEvent?.IsRecurringSeriesItem == true)
        {
            recurrenceScope = PromptRecurrenceScope(false);
            if (recurrenceScope is null)
            {
                return;
            }
        }

        await _viewModel.SaveCurrentEventAsync(recurrenceScope);
    }
    private async Task ShowSelectedTodoDialogAsync(CalendarEvent? selectedTodo = null)
    {
        var editingTodo = selectedTodo ?? _viewModel.SelectedEvent;
        if (editingTodo?.IsTodoLike != true)
        {
            return;
        }

        _viewModel.SelectEvent(editingTodo, selectEventDay: false);
        var date = editingTodo.Start.Date;
        var result = TodoEditorDialog.Show(DialogUi, new TodoEditorRequest(
            false,
            date,
            editingTodo.TodoPriority,
            editingTodo.TodoProgress,
            editingTodo.CalendarId,
            editingTodo.ColorId,
            editingTodo.Title,
            TagService.GetTodoBodyForEditing(editingTodo.Description),
            _viewModel.AvailableCalendars));
        if (result is null)
        {
            return;
        }

        _viewModel.EditorCalendarId = result.CalendarId;
        _viewModel.EditorColorId = result.ColorId;
        await _viewModel.SaveTodoAsync(
            editingTodo,
            result.DueDate,
            result.Priority,
            result.Progress,
            result.Title,
            result.Description);
    }
    private async Task ShowTodoDialogAsync()
    {
        var date = _viewModel.SelectedDay?.Date ?? DateTime.Today;
        var result = TodoEditorDialog.Show(DialogUi, new TodoEditorRequest(
            true,
            date,
            "A",
            0,
            _viewModel.EditorCalendarId,
            null,
            string.Empty,
            string.Empty,
            _viewModel.AvailableCalendars));
        if (result is null)
        {
            return;
        }

        _viewModel.EditorCalendarId = result.CalendarId;
        _viewModel.EditorColorId = result.ColorId;
        await _viewModel.SaveTodoAsync(
            result.DueDate,
            result.Priority,
            result.Progress,
            result.Title,
            result.Description);
    }
    private async Task ShowFavGCalSchedulerImportDialogAsync()
    {
        void ShowImportError(string operation, Exception ex)
        {
            var message = $"{operation}に失敗しました。\n\n{AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.Import)}";
            MessageBox.Show(this, message, "FavGCalScheduler データ移行エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        var dialogResult = FavGCalImportDialog.Show(DialogUi, new FavGCalImportDialogRequest(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FavGCalScheduler"),
            _viewModel.OAuthClientJsonPath,
            _viewModel.AvailableCalendars,
            _viewModel.EditorCalendarId,
            _viewModel.SetOAuthClientJsonPathAsync,
            async path =>
            {
                await _viewModel.SetOAuthClientJsonPathAsync(path);
                await _viewModel.AuthorizeGoogleAsync();
                return _viewModel.AvailableCalendars.ToArray();
            },
            _viewModel.AnalyzeFavGCalSchedulerImportAsync));
        if (dialogResult is null)
        {
            return;
        }

        var analysis = dialogResult.Analysis;
        if (analysis is null)
        {
            MessageBox.Show(this, "現在の移行元の解析結果を確認してから取り込んでください。", "解析が必要です",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var targetCalendarLabel = _viewModel.AvailableCalendars
            .FirstOrDefault(calendar => string.Equals(calendar.Id, dialogResult.TargetCalendarId, StringComparison.Ordinal))?.Summary
            ?? dialogResult.TargetCalendarId;
        var googleVerificationNote = dialogResult.VerifyGoogleEventsBeforeImport
            ? "\n\nGoogle照合は予定の取込とは別の同期処理です。既存予定や同期状態が更新されることがあります。照合中に移行元が変更された場合、予定の取込は中止しますが、完了済みの照合結果は残る場合があります。"
            : string.Empty;
        var importChoice = MessageBox.Show(this,
            $"解析結果と取込方針を確認してください。\n\n移行元: {Path.GetFileName(dialogResult.SourceFolder)}\n検出予定: {analysis.TotalEventCount} 件\n解析エラー（除外）: {analysis.ParseErrorCount} 件\n復元不能ToDo: {analysis.UnrestoredTodoCount} 件\n対象カレンダー: {targetCalendarLabel} ({dialogResult.TargetCalendarId})\n旧設定の反映: {(dialogResult.ImportSettings ? "する" : "しない")}\n重複予定のスキップ: {(dialogResult.SkipDuplicates ? "する" : "しない")}\nGoogle既存予定との照合: {(dialogResult.VerifyGoogleEventsBeforeImport ? "する" : "しない")}\n既存色の修復: {(dialogResult.RepairExistingColors ? "する" : "しない")}\n既存ToDo内容の修復: {(dialogResult.RepairExistingTodoDescriptions ? "する" : "しない")}{googleVerificationNote}\n\n未登録予定をGoogle Calendarへ新しい予定として登録しますか？\n[はい] Googleへ新規登録（安定ID付き）\n[いいえ] このPCへローカルのみ取り込み\n[キャンセル] 取り込みを中止",
            "FavGCalScheduler取り込み方法", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (importChoice == MessageBoxResult.Cancel) return;
        var createGoogleEvents = importChoice == MessageBoxResult.Yes;

        try
        {
            var defaultTarget = dialogResult.TargetCalendarId;
            var mappings = analysis.Calendars.ToDictionary(calendar => calendar.CalendarKey, _ => defaultTarget);
            var result = await _viewModel.ImportFavGCalSchedulerAsync(new FavGCalImportOptions(
                dialogResult.SourceFolder,
                mappings,
                ImportSettings: dialogResult.ImportSettings,
                SkipDuplicates: dialogResult.SkipDuplicates,
                VerifyGoogleEventsBeforeImport: dialogResult.VerifyGoogleEventsBeforeImport,
                MarkImportedEventsDirty: createGoogleEvents,
                DefaultTargetCalendarId: defaultTarget,
                ComparisonZipPath: string.IsNullOrWhiteSpace(dialogResult.ComparisonZipPath) ? null : dialogResult.ComparisonZipPath,
                RepairExistingColors: dialogResult.RepairExistingColors,
                RepairExistingTodoDescriptions: dialogResult.RepairExistingTodoDescriptions,
                CreateUnmatchedEventsAsNew: createGoogleEvents)
            {
                ConfirmedAnalysis = analysis
            });

            var comparisonText = result.ComparisonSummary is null
                ? ""
                : $"\n\n照合結果\n一致: {result.ComparisonSummary.MatchedCount} 件\n本アプリのみ: {result.ComparisonSummary.LocalOnlyCount} 件\nGoogleエクスポートのみ: {result.ComparisonSummary.ExportOnlyCount} 件";
            var warningText = result.Warnings.Count == 0
                ? ""
                : "\n\n確認事項:\n" + string.Join("\n", result.Warnings.Take(20));
            var postCommitWarning = string.IsNullOrWhiteSpace(result.PostCommitWarning) ? "" : $"\n\n{result.PostCommitWarning}";

            MessageBox.Show(
                this,
                $"取り込みが完了しました。\n\n追加: {result.ImportedCount} 件\n既存紐付け: {result.LinkedExistingGoogleCount} 件\n重複スキップ: {result.SkippedDuplicateCount} 件\nラベル色補正: {result.CorrectedColorCount} 件\nToDo内容修復: {result.CorrectedTodoDescriptionCount} 件\n復元不能ToDo: {result.UnrestoredTodoCount} 件\n解析エラー: {result.ParseErrorCount} 件{warningText}{postCommitWarning}{comparisonText}",
                "FavGCalSchedulerデータ移行",
                MessageBoxButton.OK,
                result.ParseErrorCount == 0 && result.PostCommitWarning is null ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (FavGCalImportSourceChangedException ex)
        {
            var message = ex.GoogleCalendarVerificationCompleted
                ? "Google Calendarの既存予定照合は完了しましたが、その後に移行元ファイルが変化したため移行データの保存は中止しました。照合によって既存予定が更新されている場合があります。内容を確認し、改めて解析してください。"
                : "移行元の解析後にファイルまたは対象フォルダが変化したため、Google照合とデータ保存を開始せず中止しました。再解析して内容を確認してください。";
            MessageBox.Show(this, message, "移行元が変更されました", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            ShowImportError("取り込み", ex);
        }
    }

    private async Task ShowSearchDialogAsync()
    {
        var result = SearchDialog.Show(DialogUi, new SearchDialogRequest(
            new DateTime(_viewModel.CurrentMonth.Year, 1, 1),
            new DateTime(_viewModel.CurrentMonth.Year, 12, 31)));
        if (result is not null)
        {
            await ShowEventListDialogAsync(
                "スケジュール一覧",
                new EventListFilter(
                    result.Query,
                    result.KindFilter,
                    result.Range,
                    result.StartDate ?? _viewModel.CurrentMonth,
                    StartDate: result.StartDate,
                    EndDate: result.EndDate));
        }
    }

    private async Task ShowEventListDialogAsync(string title, EventListFilter filter)
    {
        Task<CalendarEventSearchPage> LoadPageAsync(EventListFilter requestFilter, int pageIndex, string? snapshot, CancellationToken cancellationToken)
        {
            return _viewModel.SearchEventsPageAsync(requestFilter, pageIndex, snapshot, cancellationToken);
        }

        var initialSearch = await LoadPageAsync(filter, 0, null, CancellationToken.None);
        EventListDialog.Show(DialogUi, new EventListDialogRequest(
            title,
            initialSearch,
            filter,
            _viewModel.AvailableCalendars.ToArray(),
            LoadPageAsync,
            calendarEvent => OpenGridEventEditorAsync(calendarEvent),
            async (ids, request, expected) => await _viewModel.BulkUpdateEventsDetailedAsync(ids, request, expected),
            async (ids, expected) => await _viewModel.BulkDeleteEventsDetailedAsync(ids, expected)));
    }

    private async Task ShowReminderHistoryDialogAsync()
    {
        await ReminderHistoryDialog.ShowAsync(
            this,
            async () => (await _reminderService.LoadHistoryAsync(), await _reminderService.LoadDiagnosticsAsync()),
            async () =>
            {
                await _reminderService.CheckDueRemindersDetailedAsync(DateTimeOffset.Now);
            },
            async () =>
            {
                await _viewModel.CreateTwoMinuteReminderTestEventAsync();
                await RefreshOperationalStatusAsync();
            },
            async () => await _viewModel.RefreshGoogleReminderMetadataAsync(),
            OpenReminderHistoryItemAsync,
            async occurrenceKey => await _reminderService.RetryDeliveryAttemptAsync(occurrenceKey));
    }

    private async Task ShowSyncDiagnosticsDialogAsync()
    {
        var diagnostics = await _viewModel.LoadSyncDiagnosticsAsync();
        SyncDialogs.ShowDiagnostics(
            this,
            diagnostics,
            _viewModel.LoadSyncDiagnosticsAsync,
            _viewModel.ClearSyncDiagnosticsAsync,
            async ids => await _viewModel.ResyncFailedItemsAsync(ids),
            OpenDirtyItemFromDiagnosticsAsync,
            async ids => await _viewModel.ResyncDirtyItemsAsync(ids),
            async ids => await _viewModel.MarkDirtyItemsSyncedAsync(ids),
            async ids => await _viewModel.DiscardLocalChangesAsync(ids),
            _viewModel.RefreshGoogleReminderMetadataAsync,
            async id => await _viewModel.ResolveAmbiguousCreateAsNewAsync(id),
            async id => await _viewModel.PreviewCreateReconciliationAsync(id),
            async (preview, approved) => await _viewModel.ConfirmCreateReconciliationAsync(preview, approved),
            _viewModel.OAuthClientJsonPath);
    }

    private async Task OpenDirtyItemFromDiagnosticsAsync(string localId)
    {
        var calendarEvent = await _viewModel.FindEventByIdAsync(localId);
        if (calendarEvent is null)
        {
            MessageBox.Show(this, "対象の予定が見つかりません。", "同期診断", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await OpenGridEventEditorAsync(calendarEvent);
    }

    private async Task OpenReminderHistoryItemAsync(ReminderHistoryItem item)
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        await _viewModel.SelectReminderEventAsync(item.EventId, item.OccurrenceStart);
    }

    private async Task ShowSettingsDialogAsync()
    {
        var result = await SettingsDialog.ShowAsync(
            DialogUi,
            new SettingsDialogRequest(
                _viewModel.CreateSettingsSnapshot(),
                _viewModel.OAuthClientJsonPath,
                _viewModel.ReminderOptions,
                _viewModel.ClearScheduleLocationHistoryAsync,
                _viewModel.ClearScheduleTitleHistoryAsync,
                PlayPreviewSound,
                StopPreviewSound,
                _viewModel.SetOAuthClientJsonPathAsync,
                _viewModel.AuthorizeGoogleAsync,
                _viewModel.ClearTokensAsync,
                _viewModel.ReloadAvailableCalendarsStrictAsync,
                _viewModel.RefreshGoogleReminderMetadataAsync,
                UpdateJapaneseHolidaysAsync,
                settings => _reminderService.ShowTestNotificationDetailedAsync(CreateReminderNotifier(settings))));
        if (result is null)
        {
            return;
        }

        await _viewModel.SetOAuthClientJsonPathAsync(result.OAuthClientJsonPath);
        await _viewModel.SaveApplicationSettingsAsync(result.Settings);
        _reminderService.SetNotifier(CreateReminderNotifier());
    }

    private async Task<bool> UpdateJapaneseHolidaysAsync()
    {
        using var client = new HttpClient();
        return await JapaneseHolidayService.UpdateFromOfficialSourceAsync(
            client,
            AppPaths.JapaneseHolidayDataPath,
            _logger);
    }

    private async Task ShowMonthJumpDialogAsync()
    {
        var target = MonthJumpDialog.Show(DialogUi, _viewModel.CurrentMonth);
        if (target is null)
        {
            return;
        }

        await _viewModel.NavigateToDateAsync(target.Value);
    }

    private void PlayPreviewSound(string path, int volume)
    {
        StopPreviewSound();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            _previewSoundPlayer = new MediaPlayer { Volume = Math.Clamp(volume, 0, 100) / 100.0 };
            _previewSoundPlayer.Open(new Uri(path, UriKind.Absolute));
            _previewSoundPlayer.Play();
        }
        catch
        {
            StopPreviewSound();
        }
    }

    private void StopPreviewSound()
    {
        _previewSoundPlayer?.Stop();
        _previewSoundPlayer?.Close();
        _previewSoundPlayer = null;
    }

    private async Task DeleteSelectedEventWithOptionalConfirmationAsync()
    {
        if (_viewModel.SelectedEvent is null)
        {
            return;
        }

        RecurrenceEditScope? recurrenceScope = null;
        if (_viewModel.SelectedEvent.IsRecurringSeriesItem)
        {
            recurrenceScope = PromptRecurrenceScope(true);
            if (recurrenceScope is null)
            {
                return;
            }
        }

        if (_viewModel.ConfirmBeforeDelete)
        {
            var targetText = recurrenceScope switch
            {
                RecurrenceEditScope.ThisOccurrence => "この予定",
                RecurrenceEditScope.ThisAndFollowing => "この予定以降",
                RecurrenceEditScope.AllEvents => "すべての予定",
                _ => $"「{_viewModel.SelectedEvent.Title}」"
            };
            var result = MessageBox.Show(
                this,
                $"{targetText}を削除しますか。",
                "削除確認",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (result != MessageBoxResult.Yes)
            {
                return;
            }
        }

        await _viewModel.DeleteSelectedEventAsync(recurrenceScope);
    }

    private RecurrenceEditScope? PromptRecurrenceScope(bool isDelete)
    {
        return RunAsOwnedModal(() => RecurrenceScopeDialog.Show(DialogUi, new RecurrenceScopeDialogRequest(isDelete)));
    }

    private T RunAsOwnedModal<T>(Func<T> show)
    {
        using var suppression = _applicationInteractionGuard.EnterOwnedModal();
        return show();
    }

    private void RunAsOwnedModal(Action show)
    {
        using var suppression = _applicationInteractionGuard.EnterOwnedModal();
        show();
    }

    private async Task RunAsOwnedModalAsync(Func<Task> show)
    {
        using var suppression = _applicationInteractionGuard.EnterOwnedModal();
        await show();
    }

    private static string FormatImportErrors(IReadOnlyList<CalendarCsvImportError> errors)
    {
        var shown = errors.Take(12).Select(error => $"行 {error.RowNumber}: {error.Message}").ToList();
        if (errors.Count > shown.Count)
            shown.Add($"ほか {errors.Count - shown.Count} 件");
        return string.Join(Environment.NewLine, shown);
    }

}
