using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.Core.Services;
using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.App.Views.Dialogs;

internal static class EventListDialog
{
    internal static IReadOnlyList<string> ResultColumnHeaders { get; } =
    [
        "開始日時",
        "終了日時",
        "アラーム",
        "カレンダー",
        "場所",
        "件名",
        "内容",
        "概要"
    ];

    public static void Show(DialogUiFactory ui, EventListDialogRequest request)
    {
        var currentFilter = request.Filter;
        var paging = new EventSearchPaging<CalendarEvent>(200);
        paging.Reset(request.InitialPage.Events);
        var remoteTotal = request.InitialPage.TotalCount;
        var remotePageIndex = request.InitialPage.PageIndex;
        var remotePageCount = request.InitialPage.PageCount;
        var snapshotToken = request.InitialPage.SnapshotToken;
        var databasePaged = request.InitialPage.IsDatabasePaged;
        var searchCoordinator = new LatestSearchRequestCoordinator();
        var eventItems = new ObservableCollection<CalendarEvent>(paging.CurrentItems);
        var operationGate = new AsyncOperationGate();
        var window = ui.CreateOwnedDialog(request.Title, 1180, 680);
        window.MinWidth = 900;
        window.MinHeight = 520;
        window.ResizeMode = ResizeMode.CanResize;

        var panel = new DockPanel { Margin = new Thickness(8), LastChildFill = true };
        window.Content = panel;

        var status = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };
        window.Closing += (_, e) =>
        {
            if (!operationGate.IsRunning)
            {
                return;
            }

            e.Cancel = true;
            status.Text = "一括処理中は閉じられません。完了後に閉じてください。";
        };
        window.Closed += (_, _) => searchCoordinator.Dispose();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                window.Close();
                e.Handled = true;
            }
        };
        var grid = new DataGrid
        {
            ItemsSource = eventItems,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Extended,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            RowHeight = 22,
            FontSize = 12,
            GridLinesVisibility = DataGridGridLinesVisibility.All
        };
        var pageStatus = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        var previousPage = new Button { Content = "前へ", MinWidth = 72, Height = 28 };
        var nextPage = new Button { Content = "次へ", MinWidth = 72, Height = 28 };
        void ShowPage()
        {
            grid.UnselectAll();
            eventItems.Clear();
            foreach (var item in paging.CurrentItems) eventItems.Add(item);
            var first = remoteTotal == 0 ? 0 : remotePageIndex * paging.PageSize + 1;
            var last = Math.Min(remoteTotal, (remotePageIndex + 1) * paging.PageSize);
            pageStatus.Text = $"{first}–{last} / {remoteTotal}件 · {remotePageIndex + 1}/{remotePageCount}ページ · 選択 {grid.SelectedItems.Count}件（このページ） · {(databasePaged ? "DBページング" : "繰り返しを含む互換検索")}";
            previousPage.IsEnabled = remotePageIndex > 0;
            nextPage.IsEnabled = remotePageIndex + 1 < remotePageCount;
        }
        void PublishResults(CalendarEventSearchPage result, EventListFilter filter)
        {
            paging.Reset(result.Events);
            remoteTotal = result.TotalCount;
            remotePageIndex = result.PageIndex;
            remotePageCount = result.PageCount;
            snapshotToken = result.SnapshotToken;
            databasePaged = result.IsDatabasePaged;
            ShowPage();
            currentFilter = filter;
            if (result.WasInvalidated)
                status.Text = "検索結果が別の編集で更新されたため、先頭ページに戻りました。";
            else
                UpdateStatus(status, result.TotalCount, filter, result.WasRecurrenceExpansionTruncated, result.IsDatabasePaged);
        }
        previousPage.Click += (_, _) => DialogAsyncGuard.Run(window, async () =>
            await LoadPageAsync(request, currentFilter, remotePageIndex - 1, snapshotToken, PublishResults, status, searchCoordinator, window), "検索ページ");
        nextPage.Click += (_, _) => DialogAsyncGuard.Run(window, async () =>
            await LoadPageAsync(request, currentFilter, remotePageIndex + 1, snapshotToken, PublishResults, status, searchCoordinator, window), "検索ページ");
        grid.SelectionChanged += (_, _) =>
        {
            var first = remoteTotal == 0 ? 0 : remotePageIndex * paging.PageSize + 1;
            var last = Math.Min(remoteTotal, (remotePageIndex + 1) * paging.PageSize);
            pageStatus.Text = $"{first}–{last} / {remoteTotal}件 · {remotePageIndex + 1}/{remotePageCount}ページ · 選択 {grid.SelectedItems.Count}件（このページ） · {(databasePaged ? "DBページング" : "繰り返しを含む互換検索")}";
        };
        var pageToolbar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 4) };
        pageToolbar.Children.Add(previousPage);
        pageToolbar.Children.Add(pageStatus);
        pageToolbar.Children.Add(nextPage);
        DockPanel.SetDock(pageToolbar, Dock.Top);
        panel.Children.Add(pageToolbar);
        var searchToolbarState = CreateToolbar(request, eventItems, grid, status, currentFilter, filter => currentFilter = filter, PublishResults, window, searchCoordinator);
        var searchToolbar = searchToolbarState.Element;
        var invalidatePendingSearch = searchToolbarState.InvalidatePendingSearch;
        window.Closing += (_, _) => invalidatePendingSearch();
        DockPanel.SetDock(searchToolbar, Dock.Top);
        panel.Children.Add(searchToolbar);

        async Task EditAndReloadAsync(CalendarEvent calendarEvent)
        {
            var accepted = await operationGate.TryRunAsync(async () =>
            {
                invalidatePendingSearch();
                searchToolbar.IsEnabled = false;
                grid.IsEnabled = false;
                try
                {
                    await request.EditEventAsync(calendarEvent);
                    await ReloadAsync(request, status, PublishResults, currentFilter, remotePageIndex, snapshotToken, searchCoordinator, window);
                }
                finally
                {
                    searchToolbar.IsEnabled = true;
                    grid.IsEnabled = true;
                }
            });
            if (!accepted) status.Text = "別の一覧操作を実行中です。完了後にもう一度実行してください。";
        }

        var close = new Button { Content = "閉じる", MinWidth = 96, Height = 28 };
        close.Click += (_, _) => window.Close();
        var buttons = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = true };
        buttons.Children.Add(status);
        var buttonPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttonPanel.Children.Add(close);
        DockPanel.SetDock(buttonPanel, Dock.Right);
        buttons.Children.Add(buttonPanel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);

        grid.MouseDoubleClick += (_, e) => DialogAsyncGuard.Run(window, async () =>
        {
            var calendarEvent = DataGridDoubleClickHelper.GetEditableRowItem<CalendarEvent>(e.OriginalSource);
            if (calendarEvent is null)
            {
                return;
            }

            await EditAndReloadAsync(calendarEvent);
        }, "予定編集");
        grid.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || grid.SelectedItem is not CalendarEvent calendarEvent)
            {
                return;
            }

            e.Handled = true;
            DialogAsyncGuard.Run(window, async () =>
            {
                await EditAndReloadAsync(calendarEvent);
            }, "予定編集");
        };

        AddColumns(grid);
        var bulkToolbar = CreateBulkToolbar(ui, request, grid, searchToolbar, eventItems, status, () => currentFilter, PublishResults, invalidatePendingSearch, operationGate, window, searchCoordinator, () => (remotePageIndex, snapshotToken));
        DockPanel.SetDock(bulkToolbar, Dock.Top);
        panel.Children.Add(bulkToolbar);
        panel.Children.Add(grid);
        ShowPage();
        UpdateStatus(status, remoteTotal, currentFilter, request.InitialPage.WasRecurrenceExpansionTruncated, databasePaged);

        window.ShowDialog();
    }

    private static SearchToolbarState CreateToolbar(
        EventListDialogRequest request,
        ObservableCollection<CalendarEvent> eventItems,
        DataGrid grid,
        TextBlock status,
        EventListFilter initialFilter,
        Action<EventListFilter> updateCurrentFilter,
        Action<CalendarEventSearchPage, EventListFilter> publishResults,
        Window window,
        LatestSearchRequestCoordinator searchCoordinator)
    {
        var root = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 0, 6) };
        var firstRow = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var secondRow = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };

        var calendar = new ComboBox { MinWidth = 180, Margin = new Thickness(0, 0, 8, 0) };
        var startDate = new DatePicker { SelectedDate = GetDisplayedStart(initialFilter), Width = 150, Margin = new Thickness(0, 0, 8, 0) };
        var endDate = new DatePicker { SelectedDate = GetDisplayedEnd(initialFilter), Width = 150, Margin = new Thickness(0, 0, 8, 0) };
        var range = new ComboBox { ItemsSource = SearchRangeOptions, SelectedValuePath = "Value", DisplayMemberPath = "Label", SelectedValue = initialFilter.Range, Width = 105, Margin = new Thickness(0, 0, 8, 0) };
        var kind = new ComboBox { ItemsSource = SearchKindOptions, SelectedValuePath = "Value", DisplayMemberPath = "Label", SelectedValue = initialFilter.KindFilter, Width = 100, Margin = new Thickness(0, 0, 8, 0) };
        var query = new TextBox { Text = initialFilter.Query, MinWidth = 240, Margin = new Thickness(0, 0, 8, 0) };
        var search = new Button { Content = "検索", MinWidth = 72 };
        var cancel = new Button { Content = "中止", MinWidth = 64, IsEnabled = false, Margin = new Thickness(4, 0, 0, 0) };
        void InvalidatePendingSearch()
        {
            searchCoordinator.Invalidate();
            cancel.IsEnabled = false;
        }

        query.TextChanged += (_, _) => InvalidatePendingSearch();

        var calendarOptions = request.Calendars
            .Where(item => !string.IsNullOrWhiteSpace(item.Id))
            .DistinctBy(item => item.Id, StringComparer.Ordinal)
            .Select(item => new Option<string?>(item.Summary, item.Id))
            .Prepend(new Option<string?>("すべてのカレンダー", null))
            .ToArray();
        calendar.ItemsSource = calendarOptions;
        calendar.DisplayMemberPath = "Label";
        calendar.SelectedValuePath = "Value";
        calendar.SelectedValue = initialFilter.CalendarId;

        range.SelectionChanged += (_, _) =>
        {
            InvalidatePendingSearch();
            if (range.SelectedValue is not EventSearchRange selectedRange || selectedRange == EventSearchRange.Custom)
            {
                return;
            }

            var reference = startDate.SelectedDate ?? initialFilter.ReferenceDate;
            var (start, end) = ResolveDisplayedRange(selectedRange, reference);
            startDate.SelectedDate = start;
            endDate.SelectedDate = end;
        };
        calendar.SelectionChanged += (_, _) => InvalidatePendingSearch();
        kind.SelectionChanged += (_, _) => InvalidatePendingSearch();
        startDate.SelectedDateChanged += (_, _) => InvalidatePendingSearch();
        endDate.SelectedDateChanged += (_, _) => InvalidatePendingSearch();

        void SearchClick(object? sender, RoutedEventArgs e)
        {
            var nextFilter = CreateFilter(query, kind, range, startDate, endDate, calendar, initialFilter.ReferenceDate);
            var operation = searchCoordinator.Begin();
            cancel.IsEnabled = true;
            status.Text = "検索中です。必要なら中止できます。";
            DialogAsyncGuard.Run(window, async () =>
            {
                try
                {
                    var refreshed = await request.SearchPageAsync(nextFilter, 0, null, operation.Token);
                    if (!operation.IsCurrent || window.IsVisible == false)
                    {
                        return;
                    }

                    publishResults(refreshed, nextFilter);
                    updateCurrentFilter(nextFilter);
                }
                catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { }
                catch when (!operation.IsCurrent || !window.IsVisible)
                {
                    // A superseded request must not replace a newer result or surface a stale error.
                }
                finally
                {
                    if (operation.IsCurrent) cancel.IsEnabled = false;
                    operation.Dispose();
                }
            }, "検索");
        }

        cancel.Click += (_, _) =>
        {
            searchCoordinator.Invalidate();
            cancel.IsEnabled = false;
            status.Text = "検索を中止しました。現在の結果を保持しています。";
        };

        search.Click += SearchClick;
        query.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
            {
                return;
            }

            e.Handled = true;
            SearchClick(search, new RoutedEventArgs(Button.ClickEvent));
        };
        secondRow.Children.Add(Label("カレンダーで絞り込み"));
        secondRow.Children.Add(calendar);
        secondRow.Children.Add(Label("種別"));
        secondRow.Children.Add(kind);
        secondRow.Children.Add(Label("検索文字列"));
        secondRow.Children.Add(query);
        secondRow.Children.Add(search);
        secondRow.Children.Add(cancel);

        firstRow.Children.Add(Label("検索期間"));
        firstRow.Children.Add(startDate);
        firstRow.Children.Add(Label("〜"));
        firstRow.Children.Add(endDate);
        firstRow.Children.Add(Label("範囲"));
        firstRow.Children.Add(range);

        root.Children.Add(firstRow);
        root.Children.Add(secondRow);
        return new SearchToolbarState(root, InvalidatePendingSearch);
    }

    private static EventListFilter CreateFilter(
        TextBox query,
        ComboBox kind,
        ComboBox range,
        DatePicker startDate,
        DatePicker endDate,
        ComboBox calendar,
        DateTime fallbackReferenceDate)
    {
        var selectedStart = startDate.SelectedDate ?? fallbackReferenceDate;
        var selectedEnd = endDate.SelectedDate ?? selectedStart;
        if (selectedEnd < selectedStart)
        {
            (selectedStart, selectedEnd) = (selectedEnd, selectedStart);
            startDate.SelectedDate = selectedStart;
            endDate.SelectedDate = selectedEnd;
        }

        var selectedRange = range.SelectedValue is EventSearchRange rangeValue ? rangeValue : EventSearchRange.Custom;
        if (selectedRange != EventSearchRange.All)
        {
            selectedRange = EventSearchRange.Custom;
        }

        return new EventListFilter(
            query.Text,
            kind.SelectedValue is EventKindFilter selectedKind ? selectedKind : EventKindFilter.All,
            selectedRange,
            selectedStart,
            calendar.SelectedValue as string,
            selectedStart,
            selectedEnd);
    }

    private static void AddColumns(DataGrid grid)
    {
        grid.Columns.Add(new DataGridTextColumn { Header = ResultColumnHeaders[0], Binding = new Binding(nameof(CalendarEvent.ListStartText)), Width = 150 });
        grid.Columns.Add(new DataGridTextColumn { Header = ResultColumnHeaders[1], Binding = new Binding(nameof(CalendarEvent.ListEndText)), Width = 150 });
        grid.Columns.Add(new DataGridTextColumn { Header = ResultColumnHeaders[2], Binding = new Binding(nameof(CalendarEvent.ReminderDisplayText)), Width = 80 });
        grid.Columns.Add(new DataGridTextColumn { Header = ResultColumnHeaders[3], Binding = new Binding(nameof(CalendarEvent.CalendarId)), Width = 150 });
        grid.Columns.Add(new DataGridTextColumn { Header = ResultColumnHeaders[4], Binding = new Binding(nameof(CalendarEvent.Location)), Width = 140 });
        grid.Columns.Add(new DataGridTextColumn { Header = ResultColumnHeaders[5], Binding = new Binding(nameof(CalendarEvent.Title)), Width = 220 });
        grid.Columns.Add(new DataGridTextColumn { Header = ResultColumnHeaders[6], Binding = new Binding(nameof(CalendarEvent.DescriptionPreview)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = ResultColumnHeaders[7], Binding = new Binding(nameof(CalendarEvent.SummaryDisplayText)), Width = 240 });
    }

    private static FrameworkElement CreateBulkToolbar(
        DialogUiFactory ui,
        EventListDialogRequest request,
        DataGrid grid,
        FrameworkElement searchToolbar,
        ObservableCollection<CalendarEvent> eventItems,
        TextBlock status,
        Func<EventListFilter> getCurrentFilter,
        Action<CalendarEventSearchPage, EventListFilter> publishResults,
        Action invalidatePendingSearch,
        AsyncOperationGate operationGate,
        Window window,
        LatestSearchRequestCoordinator searchCoordinator,
        Func<(int PageIndex, string Snapshot)> getPageState)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var bulkEdit = new Button { Content = "一括編集", MinWidth = 88, Height = 26, IsEnabled = request.BulkEditAsync is not null, Margin = new Thickness(0, 0, 8, 0) };
        var bulkDelete = new Button { Content = "一括削除", MinWidth = 88, Height = 26, IsEnabled = request.BulkDeleteAsync is not null };

        async Task RunBulkOperationAsync(Func<Task> operation)
        {
            var accepted = await operationGate.TryRunAsync(async () =>
            {
                invalidatePendingSearch();
                bulkEdit.IsEnabled = false;
                bulkDelete.IsEnabled = false;
                searchToolbar.IsEnabled = false;
                grid.IsEnabled = false;
                try
                {
                    await operation();
                }
                finally
                {
                    searchToolbar.IsEnabled = true;
                    grid.IsEnabled = true;
                    bulkEdit.IsEnabled = request.BulkEditAsync is not null;
                    bulkDelete.IsEnabled = request.BulkDeleteAsync is not null;
                }
            });
            if (!accepted)
            {
                status.Text = "一括処理を実行中です。完了後に再実行してください。";
            }
        }

        bulkEdit.Click += (_, _) => DialogAsyncGuard.Run(window, async () =>
        {
            var ids = GetSelectedIds(grid);
            if (request.BulkEditAsync is null || ids.Count == 0)
            {
                status.Text = "一括編集する行を選択してください。";
                return;
            }

            invalidatePendingSearch();
            var update = BulkEventUpdateDialog.Show(ui, request.Calendars);
            if (update is null)
            {
                return;
            }

            var preview = BulkEventUpdatePreviewFormatter.Format(update, ids.Count, request.Calendars);
            if (MessageBox.Show(
                    window,
                    preview,
                    "一括変更の確認",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            await RunBulkOperationAsync(async () =>
            {
                var state = getPageState();
                var verifiedSelection = await ConfirmSelectionStillCurrentAsync(request, ids, state.PageIndex, state.Snapshot, getCurrentFilter(), publishResults, status, searchCoordinator);
                if (verifiedSelection is null)
                    return;
                var result = await request.BulkEditAsync(ids, update, verifiedSelection);
                await ReloadAsync(request, status, publishResults, getCurrentFilter(), 0, null, searchCoordinator);
                status.Text = result.FormatStatus("一括編集", "変更");
            });
        }, "一括編集");

        bulkDelete.Click += (_, _) => DialogAsyncGuard.Run(window, async () =>
        {
            var ids = GetSelectedIds(grid);
            if (request.BulkDeleteAsync is null || ids.Count == 0)
            {
                status.Text = "一括削除する行を選択してください。";
                return;
            }

            invalidatePendingSearch();
            if (MessageBox.Show("選択した予定/ToDoを削除しますか。", "一括削除", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }

            await RunBulkOperationAsync(async () =>
            {
                var state = getPageState();
                var verifiedSelection = await ConfirmSelectionStillCurrentAsync(request, ids, state.PageIndex, state.Snapshot, getCurrentFilter(), publishResults, status, searchCoordinator);
                if (verifiedSelection is null)
                    return;
                var result = await request.BulkDeleteAsync(ids, verifiedSelection);
                await ReloadAsync(request, status, publishResults, getCurrentFilter(), 0, null, searchCoordinator);
                status.Text = result.FormatStatus("一括削除", "削除");
            });
        }, "一括削除");

        panel.Children.Add(bulkEdit);
        panel.Children.Add(bulkDelete);
        return panel;
    }

    private static IReadOnlyList<string> GetSelectedIds(DataGrid grid)
    {
        return grid.SelectedItems
            .OfType<CalendarEvent>()
            .Select(item => item.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static async Task ReloadAsync(
        EventListDialogRequest request,
        TextBlock status,
        Action<CalendarEventSearchPage, EventListFilter> publishResults,
        EventListFilter filter,
        int pageIndex = 0,
        string? snapshot = null,
        LatestSearchRequestCoordinator? coordinator = null,
        Window? window = null)
    {
        using var operation = coordinator?.Begin();
        using var cancellation = operation is null ? new CancellationTokenSource() : null;
        var token = operation?.Token ?? cancellation!.Token;
        status.Text = "編集後の結果を再読み込みしています...";
        CalendarEventSearchPage refreshed;
        try
        {
            refreshed = await request.SearchPageAsync(filter, pageIndex, snapshot, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch when (operation is not null && (!operation.IsCurrent || window?.IsVisible == false)) { return; }
        if (operation is not null && !operation.IsCurrent) return;
        publishResults(refreshed, filter);
    }

    private static async Task LoadPageAsync(
        EventListDialogRequest request,
        EventListFilter filter,
        int pageIndex,
        string snapshot,
        Action<CalendarEventSearchPage, EventListFilter> publishResults,
        TextBlock status,
        LatestSearchRequestCoordinator coordinator,
        Window window)
    {
        using var operation = coordinator.Begin();
        status.Text = "検索ページを読み込んでいます...";
        CalendarEventSearchPage result;
        try
        {
            result = await request.SearchPageAsync(filter, pageIndex, snapshot, operation.Token);
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { return; }
        catch when (!operation.IsCurrent || !window.IsVisible) { return; }
        if (!operation.IsCurrent) return;
        publishResults(result, filter);
    }

    private static async Task<IReadOnlyList<CalendarEvent>?> ConfirmSelectionStillCurrentAsync(
        EventListDialogRequest request,
        IReadOnlyList<string> selectedIds,
        int pageIndex,
        string snapshot,
        EventListFilter filter,
        Action<CalendarEventSearchPage, EventListFilter> publishResults,
        TextBlock status,
        LatestSearchRequestCoordinator coordinator)
    {
        using var operation = coordinator.Begin();
        var latest = await request.SearchPageAsync(filter, pageIndex, snapshot, operation.Token);
        if (!operation.IsCurrent) return null;

        var selected = latest.Events.Where(item => selectedIds.Contains(item.Id, StringComparer.Ordinal)).ToArray();
        var selectionIsSame = !latest.WasInvalidated
            && selected.Length == selectedIds.Count
            && selected.All(item => !item.IsDeleted);
        if (selectionIsSame) return selected;

        publishResults(latest, filter);
        status.Text = "選択した行が最新データと一致しないため、一括処理を中止しました。結果を確認して再選択してください。";
        return null;
    }

    private static void ReplaceEventItems(
        ObservableCollection<CalendarEvent> eventItems,
        IEnumerable<CalendarEvent> refreshedEvents,
        DataGrid grid)
    {
        var selectedIds = GetSelectedIds(grid);
        eventItems.Clear();
        foreach (var refreshedEvent in refreshedEvents)
        {
            eventItems.Add(refreshedEvent);
        }

        foreach (var selectedEvent in EventListSelectionRestore.GetRetainedSelection(selectedIds, eventItems))
        {
            grid.SelectedItems.Add(selectedEvent);
        }
    }

    private static void UpdateStatus(
        TextBlock status,
        int resultCount,
        EventListFilter filter,
        bool recurrenceExpansionWasTruncated = false,
        bool databasePaged = false)
    {
        var recurrenceScope = filter.Range == EventSearchRange.All
            ? " 単発予定は全保存期間・繰り返しは1900〜2099年"
            : string.Empty;
        var truncation = recurrenceExpansionWasTruncated ? " 繰り返し展開上限に達したため一部結果を省略" : string.Empty;
        var pagingMode = databasePaged ? "DBからページ取得" : "繰り返しを含む互換検索";
        status.Text = $"検索期間({FormatRange(filter)}) 総件数[{resultCount}件]（{pagingMode}）{recurrenceScope}{truncation}";
    }

    private static TextBlock Label(string text)
    {
        return new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
    }

    private static void CancelSearch(CancellationTokenSource? cancellation)
    {
        try { cancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private static DateTime GetDisplayedStart(EventListFilter filter)
    {
        return filter.Range == EventSearchRange.Custom && filter.StartDate is { } start
            ? start
            : ResolveDisplayedRange(filter.Range, filter.ReferenceDate).Start;
    }

    private static DateTime GetDisplayedEnd(EventListFilter filter)
    {
        return filter.Range == EventSearchRange.Custom && filter.EndDate is { } end
            ? end
            : ResolveDisplayedRange(filter.Range, filter.ReferenceDate).End;
    }

    private static string FormatRange(EventListFilter filter)
    {
        var start = GetDisplayedStart(filter);
        var end = GetDisplayedEnd(filter);
        return filter.Range == EventSearchRange.All
            ? "全件"
            : $"{start:yyyy/MM/dd}〜{end:yyyy/MM/dd}";
    }

    private static (DateTime Start, DateTime End) ResolveDisplayedRange(EventSearchRange range, DateTime reference)
    {
        var date = reference.Date;
        return range switch
        {
            EventSearchRange.Day => (date, date),
            EventSearchRange.Month => (new DateTime(date.Year, date.Month, 1), new DateTime(date.Year, date.Month, 1).AddMonths(1).AddDays(-1)),
            EventSearchRange.All => (new DateTime(1900, 1, 1), new DateTime(2099, 12, 31)),
            _ => (new DateTime(date.Year, 1, 1), new DateTime(date.Year, 12, 31))
        };
    }

    private static IReadOnlyList<Option<EventKindFilter>> SearchKindOptions { get; } =
    [
        new("すべて", EventKindFilter.All),
        new("予定", EventKindFilter.Schedule),
        new("ToDo", EventKindFilter.Todo)
    ];

    private static IReadOnlyList<Option<EventSearchRange>> SearchRangeOptions { get; } =
    [
        new("1日", EventSearchRange.Day),
        new("月間", EventSearchRange.Month),
        new("年間", EventSearchRange.Year),
        new("期間指定", EventSearchRange.Custom),
        new("全件", EventSearchRange.All)
    ];

    private sealed record SearchToolbarState(FrameworkElement Element, Action InvalidatePendingSearch);
    private sealed record Option<T>(string Label, T Value);
}

internal sealed record EventListDialogRequest(
    string Title,
    CalendarEventSearchPage InitialPage,
    EventListFilter Filter,
    IReadOnlyList<GoogleCalendarSelectionItem> Calendars,
    Func<EventListFilter, int, string?, CancellationToken, Task<CalendarEventSearchPage>> SearchPageAsync,
    Func<CalendarEvent, Task> EditEventAsync,
    Func<IReadOnlyList<string>, BulkEventUpdateRequest, IReadOnlyList<CalendarEvent>, Task<BulkEventOperationResult>>? BulkEditAsync = null,
    Func<IReadOnlyList<string>, IReadOnlyList<CalendarEvent>, Task<BulkEventOperationResult>>? BulkDeleteAsync = null);
