using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FavGCalSchedulerClone.App.Commands;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using Microsoft.Win32;
using FavGCalSchedulerClone.Application.Services;

namespace FavGCalSchedulerClone.App.ViewModels;

public sealed partial class MainViewModel
{
    internal Func<Task>? ImportRefreshActionForTest { get; set; }
    internal Func<Task>? ImportSettingsActionForTest { get; set; }
    internal Func<Task>? ImportApplySettingsActionForTest { get; set; }
    internal Func<Task>? ImportCalendarSelectionActionForTest { get; set; }
    internal Func<Task>? ImportCalendarReloadActionForTest { get; set; }
    internal Func<AppSettings, IReadOnlyCollection<string>, CancellationToken, Task<int>>? ImportPullActionForTest { get; set; }

    public Task<CalendarCsvExportResult> ExportCurrentYearCsvAsync(string csvPath) =>
        RunExclusiveSyncDataOperationAsync(() => ExportCurrentYearCsvCoreAsync(csvPath));

    private async Task<CalendarCsvExportResult> ExportCurrentYearCsvCoreAsync(string csvPath)
    {
        OutputPathGuard.EnsureSafe(csvPath, _repository.DatabasePath, OAuthClientJsonPath);
        var events = await LoadYearEventsAsync(CurrentMonth);
        var result = await _csvService.ExportAsync(events, csvPath,
            validateDestination: path => OutputPathGuard.EnsureSafe(path, _repository.DatabasePath, OAuthClientJsonPath));
        Status = $"CSVへエクスポートしました: {result.ExportedCount} 件";
        return result;
    }

    public Task<CalendarCsvImportPreview> PreviewCsvImportAsync(string csvPath, CancellationToken cancellationToken = default) =>
        _csvService.PreviewImportAsync(csvPath, cancellationToken);

    public Task<CalendarCsvImportResult> ConfirmCsvImportAsync(
        CalendarCsvImportPreview preview,
        bool importValidRows,
        bool markImportedDirty = true,
        bool createNewGoogleEvents = false,
        CancellationToken cancellationToken = default) =>
        RunExclusiveSyncDataOperationAsync(() => ConfirmCsvImportCoreAsync(
            preview, importValidRows, markImportedDirty, createNewGoogleEvents, cancellationToken));

    public Task<CalendarCsvImportResult> ImportCsvAsync(string csvPath, bool markImportedDirty = true, bool createNewGoogleEvents = false) =>
        RunExclusiveSyncDataOperationAsync(() => ImportCsvCoreAsync(csvPath, markImportedDirty, createNewGoogleEvents));

    private async Task<CalendarCsvImportResult> ImportCsvCoreAsync(string csvPath, bool markImportedDirty, bool createNewGoogleEvents)
    {
        var preview = await _csvService.PreviewImportAsync(csvPath);
        if (preview.Errors.Count > 0)
            throw new InvalidDataException("CSV contains invalid rows. Review the import preview and explicitly approve valid rows before importing.");
        return await ConfirmCsvImportCoreAsync(preview, importValidRows: false, markImportedDirty, createNewGoogleEvents, CancellationToken.None);
    }

    private async Task<CalendarCsvImportResult> ConfirmCsvImportCoreAsync(
        CalendarCsvImportPreview preview,
        bool importValidRows,
        bool markImportedDirty,
        bool createNewGoogleEvents,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (preview.Errors.Count > 0 && !importValidRows)
            throw new InvalidOperationException("Importing valid CSV rows with errors requires explicit user approval.");

        var events = preview.ConsumeEvents();
        foreach (var calendarEvent in events)
        {
            if (string.IsNullOrWhiteSpace(calendarEvent.Id)
                || !string.IsNullOrWhiteSpace(calendarEvent.GoogleEventId)
                || calendarEvent.IsDeleted
                || calendarEvent.IsRecurrenceException)
                throw new InvalidDataException("CSV preview contains an invalid local event identity.");
            calendarEvent.IsDirty = markImportedDirty;
        }
        var createOperations = createNewGoogleEvents
            ? events.Where(item => string.IsNullOrWhiteSpace(item.GoogleEventId) && !item.IsRecurrenceException)
                .Select(item => SyncCreateOperation.CreatePending(item, JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(item))))
                .ToArray()
            : [];
        await CalendarRepositoryAtomicWriter.SaveEventsAsync(
            _repository,
            events,
            cancellationToken: cancellationToken,
            createOperations: createOperations,
            expectedNewIds: events.Select(item => item.Id).ToArray());

        var postCommitWarning = await CapturePostCommitFailureAsync(
            ImportRefreshActionForTest ?? (() => RefreshCalendarAsync()), "CSV import calendar refresh failed after durable save.");
        Status = postCommitWarning is not null
            ? postCommitWarning
            : preview.Errors.Count == 0
                ? $"CSVからインポートしました: {events.Length} 件"
                : $"CSVから有効な {events.Length} 件をインポートしました。エラー {preview.Errors.Count} 件。";
        return new CalendarCsvImportResult(events, preview.Errors) { PostCommitWarning = postCommitWarning };
    }

    public Task<FavGCalImportAnalysis> AnalyzeFavGCalSchedulerImportAsync(string sourceFolder)
    {
        return _favGCalImportService.AnalyzeAsync(sourceFolder);
    }

    public Task<FavGCalImportResult> ImportFavGCalSchedulerAsync(
        FavGCalImportOptions options,
        CancellationToken cancellationToken = default) =>
        RunExclusiveSyncDataOperationAsync(() => ConfirmedImportWorkflow.RunAsync(
            options.ConfirmedAnalysis,
            (analysis, token) => _favGCalImportService.ValidateConfirmedAnalysisAsync(options.SourceFolder, analysis, token),
            (analysis, token) => ImportFavGCalSchedulerAfterConfirmationAsync(options with { ConfirmedAnalysis = analysis }, token),
            cancellationToken,
            analysis => analysis.TryClaimForImport()));

    private async Task<FavGCalImportResult> ImportFavGCalSchedulerAfterConfirmationAsync(
        FavGCalImportOptions options,
        CancellationToken cancellationToken)
    {
        var mappedCalendarIds = options.CalendarMappings.Values
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var syncSettings = CreateSettingsSnapshot();
        var verificationCompleted = false;
        if (options.VerifyGoogleEventsBeforeImport
            && mappedCalendarIds.Length > 0
            && !string.IsNullOrWhiteSpace(syncSettings.OAuthClientJsonPath)
            && File.Exists(syncSettings.OAuthClientJsonPath))
        {
            Status = "Googleカレンダーから既存予定を確認しています...";
            syncSettings.SyncConflictPolicy = SyncConflictPolicy.SkipLocalDirty;
            if (ImportPullActionForTest is { } pullForTest)
            {
                await pullForTest(syncSettings, mappedCalendarIds, cancellationToken);
            }
            else
            {
                await _syncService.PullAsync(syncSettings, mappedCalendarIds, cancellationToken);
            }

            verificationCompleted = true;
        }

        FavGCalImportResult result;
        try
        {
            result = await _favGCalImportService.ImportAsync(options with { AnalysisAlreadyClaimed = true }, cancellationToken);
        }
        catch (FavGCalImportSourceChangedException ex) when (verificationCompleted)
        {
            throw new FavGCalImportSourceChangedException(ex.Message, ex)
            {
                GoogleCalendarVerificationCompleted = true
            };
        }

        var postCommitActions = new List<(Func<Task> Action, string LogContext, string Warning)>();
        if (options.ImportSettings)
        {
            postCommitActions.Add((
                () =>
                {
                    ApplyFavGCalSchedulerSettings(options.SourceFolder);
                    return ImportApplySettingsActionForTest?.Invoke() ?? Task.CompletedTask;
                },
                "FavGCal import settings sidecar could not be applied after event data was committed.",
                "予定データは保存済みですが、旧設定を反映できませんでした。予定を再取込せず、設定を確認してください。"));
        }

        postCommitActions.Add((
            () =>
            {
                foreach (var calendarId in mappedCalendarIds)
                {
                    if (!AvailableCalendars.Any(item => item.Id == calendarId))
                    {
                        AvailableCalendars.Add(new GoogleCalendarSelectionItem
                        {
                            Id = calendarId,
                            Summary = calendarId,
                            IsSelected = true
                        });
                    }
                }

                foreach (var calendar in AvailableCalendars)
                {
                    if (mappedCalendarIds.Contains(calendar.Id, StringComparer.Ordinal))
                    {
                        calendar.IsSelected = true;
                    }
                }

                return ImportCalendarSelectionActionForTest?.Invoke() ?? Task.CompletedTask;
            },
            "Calendar selection update failed after legacy import event data was committed.",
            "予定データは保存済みですが、カレンダー選択を反映できませんでした。予定を再取込せず、カレンダー選択を確認してください。"));
        postCommitActions.Add((ImportSettingsActionForTest ?? SaveOAuthPathAsync,
            "FavGCal import settings/calendar selection could not be persisted after event data was committed.",
            "予定データは保存済みですが、設定またはカレンダー選択の保存に失敗しました。予定を再取込せず、設定を確認してください。"));
        postCommitActions.Add((ImportCalendarReloadActionForTest ?? (() => ReloadAvailableCalendarsCoreAsync()),
            "Calendar list reload failed after legacy import data was committed.",
            "予定データは保存済みですが、カレンダー一覧の更新に失敗しました。予定を再取込せず再表示してください。"));
        postCommitActions.Add((ImportRefreshActionForTest ?? (() => RefreshCalendarAsync()),
            "Calendar refresh failed after legacy import data was committed.",
            "予定データは保存済みですが、画面更新に失敗しました。予定を再取込せず再表示してください。"));

        var failures = await FavGCalSchedulerClone.Core.Services.PostCommitActionRunner.CaptureFailuresAsync(
            postCommitActions.Select(item => item.Action));
        var postCommitWarnings = new List<string>();
        for (var index = 0; index < failures.Count; index++)
        {
            var failure = failures[index];
            if (failure is null) continue;
            try { _logger?.LogError(failure, postCommitActions[index].LogContext); }
            catch { /* Logging failure must not make durable imported data appear rolled back. */ }
            postCommitWarnings.Add(postCommitActions[index].Warning);
        }

        var postCommitWarning = postCommitWarnings.Count == 0 ? null : string.Join(Environment.NewLine, postCommitWarnings);
        Status = postCommitWarning ?? $"FavGCalSchedulerデータを取り込みました: 追加 {result.ImportedCount} 件、既存紐付け {result.LinkedExistingGoogleCount} 件、重複スキップ {result.SkippedDuplicateCount} 件、ToDo内容修復 {result.CorrectedTodoDescriptionCount} 件";
        return result with { PostCommitWarning = postCommitWarning };
    }

    private async Task<string?> CapturePostCommitFailureAsync(Func<Task> action, string logContext)
    {
        var failure = await FavGCalSchedulerClone.Core.Services.PostCommitActionRunner.CaptureFailureAsync(action);
        if (failure is null) return null;
        try { _logger?.LogError(failure, logContext); }
        catch { /* A logging failure must not turn a committed import into an apparent rollback. */ }
        return "データは保存済みですが画面更新に失敗しました。予定を再取込せず、画面を再表示してください。";
    }

    private void ApplyFavGCalSchedulerSettings(string sourceFolder)
    {
        var iniPath = Path.Combine(sourceFolder, "FavGCalScheduler.ini");
        if (!File.Exists(iniPath))
        {
            return;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = string.Empty;
        foreach (var line in File.ReadLines(iniPath))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                section = trimmed[1..^1].Trim();
                continue;
            }

            var separator = trimmed.IndexOf('=');
            if (separator < 0)
            {
                continue;
            }

            var key = trimmed[..separator].Trim();
            var value = trimmed[(separator + 1)..].Trim();
            if (section.Equals("DISP_INFO", StringComparison.OrdinalIgnoreCase)
                && new[] { "DeletePopup", "EditScheduleWindowHide", "StartWeekdayIndex", "WeekdayType", "FontSize", "BottomInfoFontSize", "ToDoRunLimitMonthCount", "ToDoCompLimitMonthCount" }
                    .Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                values[key] = value;
            }
            else if (section.Equals("APP_INFO", StringComparison.OrdinalIgnoreCase)
                     && new[] { "CreateScheduleNoHistory", "ScheduleDeaultAllDay", "ScheduleDeaultAlarmIndex" }
                         .Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                values[key] = value;
            }
            else if (section.Equals("SYNC_INFO", StringComparison.OrdinalIgnoreCase)
                     && new[] { "AddEditDelSync", "SyncIntervalMin" }.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                values[key] = value;
            }
        }

        lock (_settingsStateLock)
        {
        if (values.TryGetValue("DeletePopup", out var deletePopup))
        {
            _settings.ConfirmBeforeDelete = deletePopup != "0";
        }

        if (values.TryGetValue("ScheduleDeaultAllDay", out var defaultAllDay))
        {
            _settings.DefaultNewEventIsAllDay = defaultAllDay != "0";
        }

        if (values.TryGetValue("EditScheduleWindowHide", out var editScheduleWindowHide))
        {
            _settings.HideMainWindowWhileEditingSchedule = editScheduleWindowHide != "0";
        }

        if (values.TryGetValue("StartWeekdayIndex", out var startWeekday)
            && int.TryParse(startWeekday, out var startWeekdayIndex))
        {
            _settings.WeekStartsOnMonday = startWeekdayIndex == 1;
        }

        if (values.TryGetValue("WeekdayType", out var weekdayType)
            && int.TryParse(weekdayType, out var weekdayTypeIndex))
        {
            _settings.WeekdayDisplayType = weekdayTypeIndex switch
            {
                1 => WeekdayDisplayType.EnglishFull,
                2 => WeekdayDisplayType.JapaneseShort,
                _ => WeekdayDisplayType.EnglishShort
            };
        }

        if (values.TryGetValue("FontSize", out var fontSize) && int.TryParse(fontSize, out var fontIndex))
        {
            _settings.CalendarLabelFontSizeIndex = Math.Clamp(fontIndex + 1, 1, 3);
        }

        if (values.TryGetValue("BottomInfoFontSize", out var sideFontSize) && int.TryParse(sideFontSize, out var sideFontIndex))
        {
            _settings.SideListFontSizeIndex = Math.Clamp(sideFontIndex + 1, 1, 3);
        }

        if (values.TryGetValue("ToDoRunLimitMonthCount", out var runningLimit) && int.TryParse(runningLimit, out var runningMonths))
        {
            _settings.IncompleteTodoDisplayPeriodMonths = AppSettingsNormalizer.NormalizeTodoMonths(runningMonths);
        }

        if (values.TryGetValue("ToDoCompLimitMonthCount", out var completedLimit) && int.TryParse(completedLimit, out var completedMonths))
        {
            _settings.CompletedTodoDisplayPeriodMonths = AppSettingsNormalizer.NormalizeTodoMonths(completedMonths);
        }

        if (values.TryGetValue("CreateScheduleNoHistory", out var noHistory))
        {
            _settings.ReuseLastScheduleInput = noHistory == "0";
        }

        if (values.TryGetValue("ScheduleDeaultAlarmIndex", out var alarmIndex) && int.TryParse(alarmIndex, out var alarm))
        {
            _settings.DefaultScheduleReminderMinutes = alarm switch
            {
                1 => 0,
                2 => 5,
                3 => 10,
                4 => 30,
                5 => 60,
                _ => null
            };
        }

        if (values.TryGetValue("AddEditDelSync", out var syncAfterLocalChange))
        {
            _settings.SyncAfterLocalChange = syncAfterLocalChange != "0";
        }

        if (values.TryGetValue("SyncIntervalMin", out var syncMinutes) && int.TryParse(syncMinutes, out var interval))
        {
            _settings.AutomaticSyncIntervalMinutes = new[] { 30, 60, 120, 360 }.Contains(interval) ? interval : null;
        }
        }
    }
}
