using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Win32;

namespace FavGCalSchedulerClone.App.Views.Dialogs;

internal static class SyncDialogs
{
    public static bool? ShowPreview(Window owner, SyncPreview preview)
    {
        var window = CreateOwnedDialog(owner, "Google同期プレビュー", 780, 520);
        var panel = new DockPanel { Margin = new Thickness(12), LastChildFill = true };
        window.Content = panel;

        var summary = new TextBlock
        {
            Text = $"送信 {preview.PushCount} 件 / 取得 {preview.PullCount} 件 / 削除 {preview.DeleteCount} 件 / 競合 {preview.ConflictCount} 件 / エラー {preview.ErrorCount} 件",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        };
        DockPanel.SetDock(summary, Dock.Top);
        panel.Children.Add(summary);

        var localDeleteCount = preview.DeleteItems.Count(item => !string.Equals(item.Kind, "remote-delete", StringComparison.Ordinal));
        var remoteDeleteCount = preview.DeleteItems.Count - localDeleteCount;
        var directionAndPolicy = new TextBlock
        {
            Text = $"実行方向: ローカルから Google へ送信 {preview.PushCount} 件 / 削除 {localDeleteCount} 件、Google からローカルへ取得 {preview.PullCount} 件 / 削除 {remoteDeleteCount} 件\n"
                + $"競合時の扱い: {GetConflictPolicyWarning(preview.ConflictPolicy)}",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
            Foreground = System.Windows.Media.Brushes.DarkSlateGray
        };
        DockPanel.SetDock(directionAndPolicy, Dock.Top);
        panel.Children.Add(directionAndPolicy);

        var buttons = DialogButtons(window, "同期実行", "キャンセル");
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);

        var items = new ObservableCollection<SyncPreviewItem>(
            preview.PushItems
                .Concat(preview.PullItems)
                .Concat(preview.DeleteItems)
                .Concat(preview.ConflictItems)
                .Concat(preview.ErrorItems));
        var grid = new DataGrid
        {
            ItemsSource = items,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            IsReadOnly = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            RowHeight = 24,
            RowStyle = CreatePreviewRowStyle()
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "種別", Binding = new Binding(nameof(SyncPreviewItem.Kind)), Width = 90 });
        grid.Columns.Add(new DataGridTextColumn { Header = "カレンダー", Binding = new Binding(nameof(SyncPreviewItem.CalendarId)), Width = 120 });
        grid.Columns.Add(new DataGridTextColumn { Header = "開始", Binding = new Binding(nameof(SyncPreviewItem.Start)), Width = 150 });
        grid.Columns.Add(new DataGridTextColumn { Header = "件名", Binding = new Binding(nameof(SyncPreviewItem.Title)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "詳細", Binding = new Binding(nameof(SyncPreviewItem.Detail)), Width = 220 });
        grid.Columns.Add(new DataGridTextColumn { Header = "変更内容", Binding = new Binding(nameof(SyncPreviewItem.ChangeFieldsText)), Width = 160 });
        var fieldDiffItems = new ObservableCollection<SyncFieldDiff>();
        var fieldDiffGrid = new DataGrid
        {
            ItemsSource = fieldDiffItems,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            IsReadOnly = true,
            Height = 150,
            Margin = new Thickness(0, 8, 0, 0)
        };
        fieldDiffGrid.Columns.Add(new DataGridTextColumn { Header = "項目", Binding = new Binding(nameof(SyncFieldDiff.DisplayName)), Width = 100 });
        fieldDiffGrid.Columns.Add(new DataGridTextColumn { Header = "ローカル", Binding = new Binding(nameof(SyncFieldDiff.LocalValue)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        fieldDiffGrid.Columns.Add(new DataGridTextColumn { Header = "Google", Binding = new Binding(nameof(SyncFieldDiff.GoogleValue)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        fieldDiffGrid.Columns.Add(new DataGridCheckBoxColumn { Header = "差分", Binding = new Binding(nameof(SyncFieldDiff.IsDifferent)), Width = 60 });
        grid.SelectionChanged += (_, _) =>
        {
            fieldDiffItems.Clear();
            if (grid.SelectedItem is SyncPreviewItem selected)
            {
                foreach (var diff in selected.FieldDiffs ?? [])
                {
                    fieldDiffItems.Add(diff);
                }
            }
        };
        DockPanel.SetDock(fieldDiffGrid, Dock.Bottom);
        panel.Children.Add(fieldDiffGrid);
        panel.Children.Add(grid);

        return window.ShowDialog();
    }

    public static void ShowDiagnostics(
        Window owner,
        SyncDiagnosticsSnapshot diagnostics,
        Func<Task<SyncDiagnosticsSnapshot>> reloadDiagnosticsAsync,
        Func<Task> clearAsync,
        Func<IReadOnlyList<string>, Task<SyncResult>>? retryFailuresAsync = null,
        Func<string, Task>? openDirtyItemAsync = null,
        Func<IReadOnlyList<string>, Task<SyncResult>>? retryDirtyItemsAsync = null,
        Func<IReadOnlyList<string>, Task<int>>? markDirtyItemsSyncedAsync = null,
        Func<IReadOnlyList<string>, Task<SyncResult>>? discardDirtyItemsAsync = null,
        Func<Task<int>>? refreshGoogleRemindersAsync = null,
        Func<string, Task<SyncResult>>? resolveAmbiguousCreateAsync = null,
        Func<string, Task<CreateReconciliationPreview>>? previewCreateReconciliationAsync = null,
        Func<CreateReconciliationPreview, bool, Task<bool>>? confirmCreateReconciliationAsync = null,
        string? oauthClientPath = null)
    {
        var currentDiagnostics = diagnostics;
        var window = CreateOwnedDialog(owner, "Google同期センター", 820, 540);
        var panel = new DockPanel { Margin = new Thickness(12), LastChildFill = true };
        window.Content = panel;

        var summary = new TextBlock { Text = BuildDiagnosticsSummary(diagnostics), Margin = new Thickness(0, 0, 0, 8), FontWeight = FontWeights.SemiBold };
        DockPanel.SetDock(summary, Dock.Top);
        panel.Children.Add(summary);

        var status = new TextBlock { Margin = new Thickness(0, 0, 0, 8), Foreground = System.Windows.Media.Brushes.DarkSlateGray };
        DockPanel.SetDock(status, Dock.Top);
        panel.Children.Add(status);

        var calendarItems = new ObservableCollection<SyncCalendarDiagnostic>(diagnostics.Calendars);
        var dirtyItems = new ObservableCollection<SyncDirtyItem>(diagnostics.DirtyItems);
        var failureItems = new ObservableCollection<SyncFailureDiagnostic>(diagnostics.Failures);
        var historyItems = new ObservableCollection<SyncResult>(diagnostics.History);
        var createOperationItems = new ObservableCollection<SyncCreateOperationDiagnostic>(diagnostics.CreateOperations);
        var duplicateMappingItems = new ObservableCollection<SyncDuplicateMappingDiagnostic>(diagnostics.DuplicateMappings);
        Action updateRetryFailuresState = static () => { };
        Action updateDirtyActionState = static () => { };
        Action updateOtherActionState = static () => { };
        var syncOperationInProgress = false;
        var diagnosticsStateUnknown = false;
        window.Closing += (_, eventArgs) =>
        {
            if (syncOperationInProgress)
            {
                eventArgs.Cancel = true;
            }
        };

        async Task RunAndRefreshAsync(
            Func<Task> operation,
            Func<string> successMessage,
            Func<string>? refreshFailureMessage = null,
            UserFacingErrorOperation failureOperation = UserFacingErrorOperation.GoogleWrite,
            Func<UserFacingErrorOperation>? failureOperationProvider = null)
        {
            if (syncOperationInProgress || diagnosticsStateUnknown)
            {
                return;
            }

            syncOperationInProgress = true;
            updateRetryFailuresState();
            updateDirtyActionState();
            updateOtherActionState();
            status.Text = "同期センターの操作を実行中です...";
            var operationCompleted = false;
            try
            {
                await operation();
                operationCompleted = true;
                currentDiagnostics = await reloadDiagnosticsAsync();
                ReplaceAll(calendarItems, currentDiagnostics.Calendars);
                ReplaceAll(dirtyItems, currentDiagnostics.DirtyItems);
                ReplaceAll(failureItems, currentDiagnostics.Failures);
                ReplaceAll(historyItems, currentDiagnostics.History);
                ReplaceAll(createOperationItems, currentDiagnostics.CreateOperations);
                ReplaceAll(duplicateMappingItems, currentDiagnostics.DuplicateMappings);
                summary.Text = BuildDiagnosticsSummary(currentDiagnostics);
                updateRetryFailuresState();
                updateDirtyActionState();
                status.Text = successMessage();
            }
            catch (Exception ex)
            {
                if (!operationCompleted)
                {
                    // A local write may have committed before a later refresh failed. Reload the
                    // diagnostics best-effort so the dialog does not leave known-stale rows visible.
                    try
                    {
                        currentDiagnostics = await reloadDiagnosticsAsync();
                        diagnosticsStateUnknown = false;
                        ReplaceAll(calendarItems, currentDiagnostics.Calendars);
                        ReplaceAll(dirtyItems, currentDiagnostics.DirtyItems);
                        ReplaceAll(failureItems, currentDiagnostics.Failures);
                        ReplaceAll(historyItems, currentDiagnostics.History);
                        ReplaceAll(createOperationItems, currentDiagnostics.CreateOperations);
                        ReplaceAll(duplicateMappingItems, currentDiagnostics.DuplicateMappings);
                        summary.Text = BuildDiagnosticsSummary(currentDiagnostics);
                    }
                    catch (Exception reloadException)
                    {
                        diagnosticsStateUnknown = true;
                        Debug.WriteLine(reloadException.GetType().FullName);
                    }
                }
                else
                {
                    diagnosticsStateUnknown = true;
                }

                status.Text = operationCompleted
                    ? $"{refreshFailureMessage?.Invoke() ?? "操作は完了しました。"} 診断情報の再読み込みに失敗しました。"
                    : AppUserFacingErrorText.Format(ex, failureOperationProvider?.Invoke() ?? failureOperation);
                if (diagnosticsStateUnknown)
                {
                    status.Text += " 診断状態を取得できないため、画面を閉じて再度開くまで変更操作を無効にしました。";
                }
            }
            finally
            {
                syncOperationInProgress = false;
                updateRetryFailuresState();
                updateDirtyActionState();
                updateOtherActionState();
            }
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var clear = new Button
        {
            Content = "ログ削除",
            MinWidth = 96,
            Height = 28,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "同期ログと失敗詳細だけを削除します。未同期データは削除されません。"
        };
        var close = new Button { Content = "閉じる", MinWidth = 96, Height = 28 };
        var retryFailures = new Button { Content = "失敗分を再同期", MinWidth = 116, Height = 28, Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
        var exportDirty = new Button { Content = "未同期CSV出力", MinWidth = 116, Height = 28, Margin = new Thickness(0, 0, 8, 0) };
        var exportLog = new Button { Content = "診断ログ出力", MinWidth = 116, Height = 28, Margin = new Thickness(0, 0, 8, 0) };
        var exportPersonal = new Button { Content = "個人用詳細CSV...", MinWidth = 132, Height = 28, Margin = new Thickness(0, 0, 8, 0) };
        var refreshReminders = new Button { Content = "Google通知設定を再取得", MinWidth = 150, Height = 28, Margin = new Thickness(0, 0, 8, 0), IsEnabled = refreshGoogleRemindersAsync is not null };
        updateOtherActionState = () =>
        {
            refreshReminders.IsEnabled = !syncOperationInProgress && !diagnosticsStateUnknown && refreshGoogleRemindersAsync is not null;
            clear.IsEnabled = !syncOperationInProgress && !diagnosticsStateUnknown;
            exportDirty.IsEnabled = !diagnosticsStateUnknown;
            exportLog.IsEnabled = !diagnosticsStateUnknown;
            exportPersonal.IsEnabled = !diagnosticsStateUnknown;
            close.IsEnabled = !syncOperationInProgress;
        };
        updateOtherActionState();
        updateRetryFailuresState = () =>
        {
            retryFailures.IsEnabled = !syncOperationInProgress
                && !diagnosticsStateUnknown
                && retryFailuresAsync is not null
                && currentDiagnostics.Failures.Any(item => !string.IsNullOrWhiteSpace(item.LocalId));
        };
        updateRetryFailuresState();
        retryFailures.Click += async (_, _) =>
        {
            if (retryFailuresAsync is not null)
            {
                var ids = currentDiagnostics.Failures
                    .Select(item => item.LocalId)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                if (ConfirmBulk(owner, "失敗分を再同期", ids.Length, "失敗診断に記録された未同期データだけを再同期します。"))
                {
                    SyncResult? result = null;
                    await RunAndRefreshAsync(
                        async () => { result = await retryFailuresAsync(ids); },
                        () => BuildSyncResultStatus("失敗分の同期を再試行しました。", result, currentDiagnostics.DirtyCount),
                        () => BuildSyncResultStatus("失敗分の同期を再試行しました。", result, null));
                }
            }
        };
        refreshReminders.Click += async (_, _) =>
        {
            if (refreshGoogleRemindersAsync is not null)
            {
                await RunAndRefreshAsync(async () => await refreshGoogleRemindersAsync(), () => "Google通知設定を更新しました。");
            }
        };
        exportDirty.Click += (_, _) => ExportText(owner, "sync-share-safe.csv", SyncDiagnosticExportFormatter.FormatShareSafeCsv(currentDiagnostics), oauthClientPath);
        exportLog.Click += (_, _) => ExportText(owner, "sync-share-safe.txt", SyncDiagnosticExportFormatter.FormatShareSafeLog(currentDiagnostics), oauthClientPath);
        exportPersonal.Click += (_, _) =>
        {
            var warning = "このCSVには予定名、日時、ローカルID、カレンダーID、Google予定IDが含まれます。共有すると個人の予定情報が伝わります。OAuth token、client_secret、同期payload、自由記述の例外本文は含めません。保存先と共有相手を確認してください。\n\n個人情報を含むCSVを作成しますか？";
            if (MessageBox.Show(owner, warning, "個人用詳細CSVの確認", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                ExportText(owner, "sync-personal-details.csv", SyncDiagnosticExportFormatter.FormatPersonalCsv(currentDiagnostics), oauthClientPath);
        };
        clear.Click += async (_, _) =>
        {
            if (ConfirmBulk(owner, "ログ削除", 1, "同期ログと失敗診断を削除します。未同期データは削除されません。"))
            {
                await RunAndRefreshAsync(clearAsync, () => "同期ログを削除しました。");
            }
        };
        close.Click += (_, _) => window.Close();
        buttons.Children.Add(retryFailures);
        buttons.Children.Add(refreshReminders);
        buttons.Children.Add(exportDirty);
        buttons.Children.Add(exportLog);
        buttons.Children.Add(exportPersonal);
        buttons.Children.Add(clear);
        buttons.Children.Add(close);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);

        var tabs = new TabControl();
        var calendarGrid = new DataGrid
        {
            ItemsSource = calendarItems,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            IsReadOnly = true
        };
        calendarGrid.Columns.Add(new DataGridTextColumn { Header = "カレンダー", Binding = new Binding(nameof(SyncCalendarDiagnostic.CalendarId)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        calendarGrid.Columns.Add(new DataGridCheckBoxColumn { Header = "syncToken", Binding = new Binding(nameof(SyncCalendarDiagnostic.HasSyncToken)), Width = 90 });
        calendarGrid.Columns.Add(new DataGridTextColumn { Header = "未同期", Binding = new Binding(nameof(SyncCalendarDiagnostic.DirtyCount)), Width = 80 });
        tabs.Items.Add(new TabItem { Header = "カレンダー", Content = calendarGrid });

        var dirtyGrid = new DataGrid
        {
            ItemsSource = dirtyItems,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Extended,
            SelectionUnit = DataGridSelectionUnit.FullRow
        };
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "種別", Binding = new Binding(nameof(SyncDirtyItem.Kind)), Width = 70 });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "操作", Binding = new Binding(nameof(SyncDirtyItem.Operation)), Width = 70 });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "カレンダー", Binding = new Binding(nameof(SyncDirtyItem.CalendarId)), Width = 120 });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "開始", Binding = new Binding(nameof(SyncDirtyItem.Start)), Width = 150 });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "件名", Binding = new Binding(nameof(SyncDirtyItem.Title)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "Google ID", Binding = new Binding(nameof(SyncDirtyItem.GoogleEventId)), Width = 140 });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "作成照合状態", Binding = new Binding(nameof(SyncDirtyItem.CreateOperationState)), Width = 115 });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "安定ID", Binding = new Binding(nameof(SyncDirtyItem.StableRemoteId)), Width = 150 });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "照合理由", Binding = new Binding(nameof(SyncDirtyItem.CreateOperationReason)), Width = 240 });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "更新", Binding = new Binding(nameof(SyncDirtyItem.UpdatedAt)), Width = 150 });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "失敗理由", Binding = new Binding(nameof(SyncDirtyItem.FailureReason)), Width = 180 });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "詳細", Binding = new Binding(nameof(SyncDirtyItem.ErrorMessage)), Width = 220 });
        dirtyGrid.Columns.Add(new DataGridTextColumn { Header = "変更内容", Binding = new Binding(nameof(SyncDirtyItem.ChangeFieldsText)), Width = 160 });
        dirtyGrid.LoadingRow += (_, e) =>
        {
            if (e.Row.Item is SyncDirtyItem { CreateOperationState: "OutcomeUnknown" or "Held" or "Orphaned" } item)
            {
                e.Row.ToolTip = string.IsNullOrWhiteSpace(item.CreateOperationReason)
                    ? "作成結果を確認できていません。再登録せず、同期時に同じ安定IDで照合します。"
                    : item.CreateOperationReason;
            }
        };
        var createOperationGrid = new DataGrid
        {
            ItemsSource = createOperationItems,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow
        };
        createOperationGrid.Columns.Add(new DataGridTextColumn { Header = "状態", Binding = new Binding(nameof(SyncCreateOperationDiagnostic.State)), Width = 110 });
        createOperationGrid.Columns.Add(new DataGridTextColumn { Header = "ローカル予定ID", Binding = new Binding(nameof(SyncCreateOperationDiagnostic.LocalEventId)), Width = 160 });
        createOperationGrid.Columns.Add(new DataGridTextColumn { Header = "ローカル行", Binding = new Binding(nameof(SyncCreateOperationDiagnostic.LocalRowStateText)), Width = 120 });
        createOperationGrid.Columns.Add(new DataGridTextColumn { Header = "intent数", Binding = new Binding(nameof(SyncCreateOperationDiagnostic.OperationCountForLocal)), Width = 65 });
        createOperationGrid.Columns.Add(new DataGridTextColumn { Header = "ローカルカレンダー", Binding = new Binding(nameof(SyncCreateOperationDiagnostic.LocalCalendarId)), Width = 140 });
        createOperationGrid.Columns.Add(new DataGridTextColumn { Header = "同期先", Binding = new Binding(nameof(SyncCreateOperationDiagnostic.IntentCalendarId)), Width = 140 });
        createOperationGrid.Columns.Add(new DataGridTextColumn { Header = "安定ID", Binding = new Binding(nameof(SyncCreateOperationDiagnostic.RemoteEventId)), Width = 180 });
        createOperationGrid.Columns.Add(new DataGridTextColumn { Header = "保留理由 / 次の対応", Binding = new Binding(nameof(SyncCreateOperationDiagnostic.ReasonText)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var duplicateMappingGrid = new DataGrid
        {
            ItemsSource = duplicateMappingItems,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            IsReadOnly = true,
            Height = 112
        };
        duplicateMappingGrid.Columns.Add(new DataGridTextColumn { Header = "同期先", Binding = new Binding(nameof(SyncDuplicateMappingDiagnostic.CalendarId)), Width = 140 });
        duplicateMappingGrid.Columns.Add(new DataGridTextColumn { Header = "Google ID", Binding = new Binding(nameof(SyncDuplicateMappingDiagnostic.RemoteEventId)), Width = 180 });
        duplicateMappingGrid.Columns.Add(new DataGridTextColumn { Header = "重複関係", Binding = new Binding(nameof(SyncDuplicateMappingDiagnostic.RelationText)), Width = 120 });
        duplicateMappingGrid.Columns.Add(new DataGridTextColumn { Header = "ローカル予定ID", Binding = new Binding(nameof(SyncDuplicateMappingDiagnostic.LocalEventIdsText)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        duplicateMappingGrid.Columns.Add(new DataGridTextColumn { Header = "intent ID", Binding = new Binding(nameof(SyncDuplicateMappingDiagnostic.OperationIdsText)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var dirtyPanel = new DockPanel();
        var dirtyButtons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        var openDirty = new Button { Content = "選択行を開く", MinWidth = 104, Height = 28, Margin = new Thickness(0, 0, 8, 0), IsEnabled = openDirtyItemAsync is not null };
        var retryDirty = new Button { Content = "選択行を再同期", MinWidth = 116, Height = 28, Margin = new Thickness(0, 0, 8, 0), IsEnabled = retryDirtyItemsAsync is not null };
        var reconcileCreate = new Button { Content = "安定IDで再照合...", MinWidth = 132, Height = 28, IsEnabled = false };
        var reconcileOperation = new Button { Content = "選択intentを安定IDで照合...", MinWidth = 176, Height = 28, IsEnabled = false };
        var markSynced = new Button { Content = "同期済み扱い", MinWidth = 110, Height = 28, Margin = new Thickness(0, 0, 8, 0), IsEnabled = markDirtyItemsSyncedAsync is not null };
        var discardLocal = new Button { Content = "ローカル変更破棄", MinWidth = 120, Height = 28, IsEnabled = discardDirtyItemsAsync is not null };
        var resolveCreate = new Button { Content = "新規として登録...", MinWidth = 126, Height = 28, IsEnabled = resolveAmbiguousCreateAsync is not null };
        openDirty.IsEnabled = false;
        retryDirty.IsEnabled = false;
        markSynced.IsEnabled = false;
        discardLocal.IsEnabled = false;
        resolveCreate.IsEnabled = false;

        void UpdateDirtyActionState()
        {
            var hasSelection = GetSelectedDirtyIds(dirtyGrid).Count > 0;
            openDirty.IsEnabled = !syncOperationInProgress && !diagnosticsStateUnknown && hasSelection && openDirtyItemAsync is not null;
            retryDirty.IsEnabled = !syncOperationInProgress && !diagnosticsStateUnknown && hasSelection && retryDirtyItemsAsync is not null;
            markSynced.IsEnabled = !syncOperationInProgress && !diagnosticsStateUnknown && hasSelection && markDirtyItemsSyncedAsync is not null;
            discardLocal.IsEnabled = !syncOperationInProgress && !diagnosticsStateUnknown && hasSelection && discardDirtyItemsAsync is not null;
            var selectedRows = dirtyGrid.SelectedItems.OfType<SyncDirtyItem>().ToArray();
            var selectedOperation = createOperationGrid.SelectedItem as SyncCreateOperationDiagnostic;
            reconcileCreate.IsEnabled = !syncOperationInProgress && !diagnosticsStateUnknown
                && previewCreateReconciliationAsync is not null
                && confirmCreateReconciliationAsync is not null
                && ((selectedRows.Length == 1
                    && selectedRows[0].CreateOperationState is nameof(SyncCreateOperationState.OutcomeUnknown)
                        or nameof(SyncCreateOperationState.Held))
                    || selectedOperation?.CanPreviewReconciliation == true);
            reconcileOperation.IsEnabled = !syncOperationInProgress && !diagnosticsStateUnknown
                && previewCreateReconciliationAsync is not null
                && confirmCreateReconciliationAsync is not null
                && selectedOperation?.CanPreviewReconciliation == true;
            resolveCreate.IsEnabled = !syncOperationInProgress && !diagnosticsStateUnknown
                && resolveAmbiguousCreateAsync is not null
                && selectedRows.Length == 1
                && string.IsNullOrWhiteSpace(selectedRows[0].GoogleEventId)
                && selectedRows[0].FailureReason?.Contains("Google Event IDのない未同期予定", StringComparison.Ordinal) == true;
        }

        updateDirtyActionState = UpdateDirtyActionState;
        dirtyGrid.SelectionChanged += (_, _) =>
        {
            if (dirtyGrid.SelectedItems.Count > 0) createOperationGrid.SelectedItem = null;
            updateDirtyActionState();
        };
        createOperationGrid.SelectionChanged += (_, _) =>
        {
            if (createOperationGrid.SelectedItem is not null) dirtyGrid.UnselectAll();
            updateDirtyActionState();
        };
        updateDirtyActionState();

        openDirty.Click += (_, _) => DialogAsyncGuard.Run(window, async () =>
        {
            if (openDirtyItemAsync is not null && GetSelectedDirtyIds(dirtyGrid).FirstOrDefault() is { } id)
            {
                await openDirtyItemAsync(id);
                window.Close();
            }
        }, "未同期データを開く");
        retryDirty.Click += async (_, _) =>
        {
            var ids = GetSelectedDirtyIds(dirtyGrid);
            if (retryDirtyItemsAsync is not null && ConfirmBulk(owner, "選択行を再同期", ids.Count, "選択した未同期データだけを Google へ送信します。"))
            {
                SyncResult? result = null;
                await RunAndRefreshAsync(
                    async () => { result = await retryDirtyItemsAsync(ids); },
                    () => BuildSyncResultStatus("選択した未同期データの再同期が完了しました。", result, currentDiagnostics.DirtyCount),
                    () => BuildSyncResultStatus("選択した未同期データの再同期が完了しました。", result, null));
            }
        };
        async Task PreviewAndConfirmReconciliationAsync(string localId)
        {
            if (previewCreateReconciliationAsync is null || confirmCreateReconciliationAsync is null) return;
            var reconciliationConfirmed = false;
            var reconciliationStatus = "";
            var failureOperation = UserFacingErrorOperation.GooglePreview;
            await RunAndRefreshAsync(async () =>
            {
                var preview = await previewCreateReconciliationAsync(localId);
                if (!preview.CanConfirm)
                {
                    reconciliationStatus = preview.Message;
                    return;
                }

                var detail = $"ローカル: {preview.LocalTitle} / {preview.LocalStart}\n"
                    + $"Google: {preview.RemoteTitle} / {preview.RemoteStart}\n"
                    + $"カレンダー: {preview.CalendarId}\n安定ID: {preview.StableRemoteId}\nETag: {preview.RemoteETag}\n\n"
                    + "この安定IDとmarkerの一致を確認しました。承認すると、同じ予定へローカル情報を関連付けます。新しい予定の登録やGoogle側の変更は行いません。";
                if (MessageBox.Show(owner, detail, "安定IDの再照合を承認", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    reconciliationStatus = "再照合の確定をキャンセルしました。ローカル状態は変更していません。";
                    return;
                }

                failureOperation = UserFacingErrorOperation.LocalSyncMutation;
                if (!await confirmCreateReconciliationAsync(preview, true))
                    throw new InvalidOperationException("再照合を確定できませんでした。もう一度プレビューして状態を確認してください。");
                reconciliationConfirmed = true;
            }, () => reconciliationConfirmed ? "安定IDの再照合が完了しました。" : reconciliationStatus,
                () => reconciliationConfirmed ? "再照合は完了しましたが、診断情報を再読み込みできませんでした。" : reconciliationStatus,
                failureOperationProvider: () => failureOperation);
        }
        reconcileCreate.Click += async (_, _) =>
        {
            var operation = createOperationGrid.SelectedItem as SyncCreateOperationDiagnostic;
            var localId = operation?.CanPreviewReconciliation == true
                ? operation.LocalEventId
                : dirtyGrid.SelectedItems.OfType<SyncDirtyItem>().SingleOrDefault()?.LocalId;
            if (!string.IsNullOrWhiteSpace(localId)) await PreviewAndConfirmReconciliationAsync(localId);
        };
        reconcileOperation.Click += async (_, _) =>
        {
            if (createOperationGrid.SelectedItem is SyncCreateOperationDiagnostic { CanPreviewReconciliation: true } selected)
                await PreviewAndConfirmReconciliationAsync(selected.LocalEventId);
        };
        markSynced.Click += async (_, _) =>
        {
            var ids = GetSelectedDirtyIds(dirtyGrid);
            if (markDirtyItemsSyncedAsync is not null && ConfirmBulk(owner, "選択行を同期済み扱い", ids.Count, "Googleへ送信せず未同期状態を解除します。実行前に自動バックアップを作成します。"))
            {
                var updated = 0;
                await RunAndRefreshAsync(
                    async () => { updated = await markDirtyItemsSyncedAsync(ids); },
                    () => $"選択した {updated} 件を同期済み扱いにしました。",
                    failureOperation: UserFacingErrorOperation.LocalSyncMutation);
            }
        };
        discardLocal.Click += async (_, _) =>
        {
            var ids = GetSelectedDirtyIds(dirtyGrid);
            if (discardDirtyItemsAsync is not null && ConfirmBulk(owner, "選択行のローカル変更を破棄", ids.Count, "Googleから再取得できるものだけ復元し、ローカル新規は削除します。実行前に自動バックアップを作成します。"))
            {
                SyncResult? result = null;
                await RunAndRefreshAsync(
                    async () => { result = await discardDirtyItemsAsync(ids); },
                    () => BuildSyncResultStatus("選択したローカル変更の破棄が完了しました。", result, currentDiagnostics.DirtyCount),
                    () => BuildSyncResultStatus("選択したローカル変更の破棄が完了しました。", result, null),
                    UserFacingErrorOperation.LocalSyncMutation);
            }
        };
        resolveCreate.Click += async (_, _) =>
        {
            var selected = dirtyGrid.SelectedItems.OfType<SyncDirtyItem>().SingleOrDefault();
            if (selected is null || resolveAmbiguousCreateAsync is null)
            {
                return;
            }

            SyncResult? result = null;
            await RunAndRefreshAsync(
                async () => { result = await resolveAmbiguousCreateAsync(selected.LocalId); },
                () => BuildSyncResultStatus("明示確認した予定の新規登録を実行しました。", result, currentDiagnostics.DirtyCount));
        };
        dirtyButtons.Children.Add(openDirty);
        dirtyButtons.Children.Add(retryDirty);
        dirtyButtons.Children.Add(reconcileCreate);
        dirtyButtons.Children.Add(markSynced);
        dirtyButtons.Children.Add(discardLocal);
        dirtyButtons.Children.Add(resolveCreate);
        DockPanel.SetDock(dirtyButtons, Dock.Top);
        dirtyPanel.Children.Add(dirtyButtons);
        dirtyPanel.Children.Add(dirtyGrid);
        tabs.Items.Add(new TabItem { Header = "未同期", Content = dirtyPanel });

        var operationPanel = new Grid();
        operationPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        operationPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        operationPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        operationPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        operationPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(112) });
        var operationHelp = new TextBlock
        {
            Text = "未確定intentは操作単位で表示します。孤児・複数intent・重複mappingは自動変更しません。安定ID照合は対象を1件に特定できる場合だけpreviewし、Google値・ETagを確認して明示承認します。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        Grid.SetRow(operationHelp, 0);
        operationPanel.Children.Add(operationHelp);
        Grid.SetRow(reconcileOperation, 1);
        reconcileOperation.HorizontalAlignment = HorizontalAlignment.Left;
        reconcileOperation.Margin = new Thickness(0, 0, 0, 6);
        operationPanel.Children.Add(reconcileOperation);
        Grid.SetRow(createOperationGrid, 2);
        operationPanel.Children.Add(createOperationGrid);
        var duplicateHelp = new TextBlock { Text = "同一canonical calendar内で複数行または複数intentが参照するID。自動統合・削除は行いません。", Margin = new Thickness(0, 6, 0, 4) };
        Grid.SetRow(duplicateHelp, 3);
        operationPanel.Children.Add(duplicateHelp);
        Grid.SetRow(duplicateMappingGrid, 4);
        operationPanel.Children.Add(duplicateMappingGrid);
        tabs.Items.Add(new TabItem { Header = "作成保留・重複", Content = operationPanel });

        var failureGrid = new DataGrid
        {
            ItemsSource = failureItems,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            IsReadOnly = true
        };
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "時刻", Binding = new Binding(nameof(SyncFailureDiagnostic.OccurredAt)), Width = 150 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "方向", Binding = new Binding(nameof(SyncFailureDiagnostic.Direction)), Width = 60 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "操作", Binding = new Binding(nameof(SyncFailureDiagnostic.Operation)), Width = 70 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "種別", Binding = new Binding(nameof(SyncFailureDiagnostic.Kind)), Width = 70 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "カレンダー", Binding = new Binding(nameof(SyncFailureDiagnostic.CalendarId)), Width = 120 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "syncToken", Binding = new Binding(nameof(SyncFailureDiagnostic.SyncTokenPresent)), Width = 80 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "pageToken", Binding = new Binding(nameof(SyncFailureDiagnostic.PageToken)), Width = 100 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "分類", Binding = new Binding(nameof(SyncFailureDiagnostic.FailureCategory)), Width = 110 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "開始日時", Binding = new Binding(nameof(SyncFailureDiagnostic.Start)), Width = 150 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "件名", Binding = new Binding(nameof(SyncFailureDiagnostic.Title)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "Google ID", Binding = new Binding(nameof(SyncFailureDiagnostic.GoogleEventId)), Width = 130 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "HTTP", Binding = new Binding(nameof(SyncFailureDiagnostic.HttpStatusCode)), Width = 70 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "失敗理由", Binding = new Binding(nameof(SyncFailureDiagnostic.FailureReason)), Width = 220 });
        failureGrid.Columns.Add(new DataGridTextColumn { Header = "例外", Binding = new Binding(nameof(SyncFailureDiagnostic.ExceptionMessage)), Width = 220 });
        tabs.Items.Add(new TabItem { Header = "失敗詳細", Content = failureGrid });

        var historyGrid = new DataGrid
        {
            ItemsSource = historyItems,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            IsReadOnly = true
        };
        historyGrid.Columns.Add(new DataGridTextColumn { Header = "終了", Binding = new Binding(nameof(SyncResult.FinishedAt)), Width = 160 });
        historyGrid.Columns.Add(new DataGridTextColumn { Header = "送信", Binding = new Binding(nameof(SyncResult.Pushed)), Width = 60 });
        historyGrid.Columns.Add(new DataGridTextColumn { Header = "取得", Binding = new Binding(nameof(SyncResult.Pulled)), Width = 60 });
        historyGrid.Columns.Add(new DataGridTextColumn { Header = "競合", Binding = new Binding(nameof(SyncResult.Conflicts)), Width = 60 });
        historyGrid.Columns.Add(new DataGridTextColumn { Header = "失敗", Binding = new Binding(nameof(SyncResult.Failed)), Width = 60 });
        historyGrid.Columns.Add(new DataGridTextColumn { Header = "詳細", Binding = new Binding(nameof(SyncResult.Message)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        tabs.Items.Add(new TabItem { Header = "ログ", Content = historyGrid });
        panel.Children.Add(tabs);

        window.ShowDialog();
    }

    private static string BuildDiagnosticsSummary(SyncDiagnosticsSnapshot diagnostics)
    {
        var last = diagnostics.LastResult;
        var unknown = diagnostics.DirtyItems.Count(item => item.CreateOperationState == "OutcomeUnknown");
        var held = diagnostics.DirtyItems.Count(item => item.CreateOperationState is "Held" or "Orphaned");
        var lastText = last is null
            ? "最後の同期結果はありません。"
            : $"最後の同期応答: {last.FinishedAt:yyyy/MM/dd HH:mm:ss} / {last.SummaryText}";
        return $"ローカル未同期: {diagnostics.DirtyCount} 件 / 作成結果不明: {unknown} 件 / 作成保留: {held} 件 / 同期エラー: {diagnostics.Failures.Count} 件\n{lastText}";
    }

    private static void ReplaceAll<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    private static Style CreatePreviewRowStyle()
    {
        var style = new Style(typeof(DataGridRow));
        style.Triggers.Add(new DataTrigger { Binding = new Binding(nameof(SyncPreviewItem.Kind)), Value = "push", Setters = { new Setter(Control.BackgroundProperty, System.Windows.Media.Brushes.Honeydew) } });
        style.Triggers.Add(new DataTrigger { Binding = new Binding(nameof(SyncPreviewItem.Kind)), Value = "pull", Setters = { new Setter(Control.BackgroundProperty, System.Windows.Media.Brushes.AliceBlue) } });
        style.Triggers.Add(new DataTrigger { Binding = new Binding(nameof(SyncPreviewItem.Kind)), Value = "delete", Setters = { new Setter(Control.BackgroundProperty, System.Windows.Media.Brushes.MistyRose) } });
        style.Triggers.Add(new DataTrigger { Binding = new Binding(nameof(SyncPreviewItem.Kind)), Value = "remote-delete", Setters = { new Setter(Control.BackgroundProperty, System.Windows.Media.Brushes.MistyRose) } });
        style.Triggers.Add(new DataTrigger { Binding = new Binding(nameof(SyncPreviewItem.Kind)), Value = "error", Setters = { new Setter(Control.BackgroundProperty, System.Windows.Media.Brushes.LemonChiffon) } });
        return style;
    }

    private static Window CreateOwnedDialog(Window owner, string title, double width, double height) =>
        new()
        {
            Owner = owner,
            Title = title,
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false
        };

    private static StackPanel DialogButtons(Window window, string okText, string cancelText)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var ok = new Button { Content = okText, MinWidth = 96, Height = 28, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = cancelText, MinWidth = 96, Height = 28, IsCancel = true };
        ok.Click += (_, _) =>
        {
            window.DialogResult = true;
            window.Close();
        };
        cancel.Click += (_, _) =>
        {
            window.DialogResult = false;
            window.Close();
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        return buttons;
    }

    private static IReadOnlyList<string> GetSelectedDirtyIds(DataGrid dirtyGrid)
    {
        return dirtyGrid.SelectedItems
            .OfType<SyncDirtyItem>()
            .Select(item => item.LocalId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static bool ConfirmBulk(Window owner, string operation, int count, string impact)
    {
        if (count <= 0)
        {
            MessageBox.Show(owner, "対象行を選択してください。", operation, MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        var message = $"{operation}を実行します。\n対象件数: {count} 件\n影響範囲: {impact}";
        return MessageBox.Show(owner, message, operation, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private static string GetConflictPolicyWarning(SyncConflictPolicy conflictPolicy) => conflictPolicy switch
    {
        SyncConflictPolicy.SkipLocalDirty => "ローカルの未同期変更を保持して通常フィールドをスキップします。",
        SyncConflictPolicy.PreferLocal => "ローカルの変更をGoogleへ送信します。",
        SyncConflictPolicy.PreferGoogle => "Google側の内容でローカル予定を更新します。",
        _ => "競合時の設定を判別できません。実行前に設定を確認してください。"
    };

    private static string BuildSyncResultStatus(string successMessage, SyncResult? result, int? remainingDirtyCount)
    {
        if (result is null)
        {
            return remainingDirtyCount is int remaining
                ? $"{successMessage} 未同期残数 {remaining} 件。"
                : successMessage;
        }

        var outcome = result.Failed > 0
            ? "一部の同期に失敗しました。Google同期診断を確認してください。"
            : result.Conflicts > 0
                ? "競合が発生しました。Google同期診断を確認してください。"
            : remainingDirtyCount is > 0
                    ? "未同期データが残っています。"
                    : successMessage;
        var remainingText = remainingDirtyCount is int count ? $" / 未同期残数 {count} 件" : string.Empty;
        return $"{outcome} {result.SummaryText}{remainingText}。{result.Message}";
    }

    private static void ExportText(Window owner, string fileName, string content, string? oauthClientPath)
    {
        try
        {
            var dialog = new SaveFileDialog { FileName = fileName, Filter = "Text files (*.txt;*.csv)|*.txt;*.csv|All files (*.*)|*.*" };
            if (dialog.ShowDialog(owner) == true)
            {
                OutputPathGuard.EnsureSafe(dialog.FileName, AppPaths.DatabasePath, oauthClientPath);
                var fullPath = Path.GetFullPath(dialog.FileName);
                var temporaryPath = Path.Combine(Path.GetDirectoryName(fullPath)!, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
                var created = false;
                try
                {
                    using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var writer = new StreamWriter(stream, Encoding.UTF8))
                    {
                        created = true;
                        writer.Write(content);
                    }
                    OutputPathGuard.EnsureSafe(fullPath, AppPaths.DatabasePath, oauthClientPath);
                    File.Move(temporaryPath, fullPath, true);
                    created = false;
                }
                finally
                {
                    if (created && File.Exists(temporaryPath)) File.Delete(temporaryPath);
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.DiagnosticsExport), "診断データ出力エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

}
