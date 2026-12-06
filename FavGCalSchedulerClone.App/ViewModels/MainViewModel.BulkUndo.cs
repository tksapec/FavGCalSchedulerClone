using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using System.Text.Json;

namespace FavGCalSchedulerClone.App.ViewModels;

public sealed partial class MainViewModel
{
    public async Task<int> BulkUpdateEventsAsync(
        IReadOnlyCollection<string> localIds,
        BulkEventUpdateRequest request)
        => (await BulkUpdateEventsDetailedAsync(localIds, request)).AffectedCount;

    public async Task<BulkEventOperationResult> BulkUpdateEventsDetailedAsync(
        IReadOnlyCollection<string> localIds,
        BulkEventUpdateRequest request,
        IReadOnlyCollection<CalendarEvent>? expectedSelection = null)
    {
        var outcome = await RunExclusiveSyncDataOperationAsync(async () =>
        {
            var targets = await LoadBulkOperationTargetsAsync(localIds);
            var expectedSnapshots = expectedSelection?.Select(UndoService.Clone).ToArray();
            if (!request.HasUpdates)
            {
                return (Result: CreateBulkOperationResult(targets, affectedCount: 0, unchangedCount: targets.Events.Count), Persisted: false);
            }

            var undoSnapshots = new List<CalendarEvent>();
            var writes = new List<CalendarEvent>();
            var createOperations = new List<SyncCreateOperation>();
            var updated = 0;
            var unchanged = 0;
            var todoReminderSkipped = 0;
            foreach (var calendarEvent in targets.Events)
            {
                var original = UndoService.Clone(calendarEvent);
                if (request.UpdatesCalendar && !string.IsNullOrWhiteSpace(request.CalendarId))
                {
                    calendarEvent.CalendarId = request.CalendarId;
                }

                if (request.UpdatesColor)
                {
                    calendarEvent.ColorId = request.ColorId;
                }

                if (request.UpdatesReminder)
                {
                    if (calendarEvent.IsTodoLike)
                    {
                        todoReminderSkipped++;
                    }
                    else
                    {
                        ApplyBulkReminderUpdate(calendarEvent, request);
                    }
                }

                if (!HasBulkEditableChanges(original, calendarEvent))
                {
                    unchanged++;
                    continue;
                }

                undoSnapshots.Add(original);
                calendarEvent.IsDirty = true;
                NormalizeTimedEventTimeZoneOffsets(calendarEvent);
                writes.AddRange(PrepareCalendarMoveWrites(calendarEvent, original, createOperations));
                updated++;
            }

            var result = CreateBulkOperationResult(targets, updated, todoReminderSkipped, unchanged);
            if (writes.Count == 0)
            {
                return (Result: result, Persisted: false);
            }

            await CalendarRepositoryAtomicWriter.SaveEventsAsync(
                _repository, writes, createOperations: createOperations, expectedEvents: expectedSnapshots);
            CaptureUndo("一括編集", undoSnapshots);
            return (Result: result, Persisted: true);
        });

        if (!outcome.Persisted)
        {
            Status = "一括編集: 変更なし";
            return outcome.Result;
        }

        await RefreshCalendarAsync();
        Status = $"一括編集しました: {outcome.Result.AffectedCount} 件";
        await SyncAfterLocalChangeAsync();
        return outcome.Result;
    }

    public async Task<int> BulkDeleteEventsAsync(IReadOnlyCollection<string> localIds)
        => (await BulkDeleteEventsDetailedAsync(localIds)).AffectedCount;

    public async Task<BulkEventOperationResult> BulkDeleteEventsDetailedAsync(
        IReadOnlyCollection<string> localIds,
        IReadOnlyCollection<CalendarEvent>? expectedSelection = null)
    {
        var outcome = await RunExclusiveSyncDataOperationAsync(async () =>
        {
            var targets = await LoadBulkOperationTargetsAsync(localIds);
            var expectedSnapshots = expectedSelection?.Select(UndoService.Clone).ToArray();
            var undoSnapshots = new List<CalendarEvent>();
            var writes = new List<CalendarEvent>();
            var unchanged = 0;
            foreach (var calendarEvent in targets.Events)
            {
                if (calendarEvent.IsDeleted)
                {
                    unchanged++;
                    continue;
                }

                undoSnapshots.Add(UndoService.Clone(calendarEvent));
                calendarEvent.IsDeleted = true;
                calendarEvent.IsDirty = true;
                writes.Add(calendarEvent);
            }

            var result = CreateBulkOperationResult(targets, writes.Count, unchangedCount: unchanged);
            if (writes.Count == 0)
            {
                return (Result: result, Persisted: false);
            }

            await CalendarRepositoryAtomicWriter.SaveEventsAsync(
                _repository, writes, expectedEvents: expectedSnapshots);
            CaptureUndo("一括削除", undoSnapshots);
            return (Result: result, Persisted: true);
        });

        if (!outcome.Persisted)
        {
            Status = "一括削除: 対象なし";
            return outcome.Result;
        }

        SelectedEvent = null;
        await RefreshCalendarAsync();
        Status = $"一括削除しました: {outcome.Result.AffectedCount} 件";
        await SyncAfterLocalChangeAsync();
        return outcome.Result;
    }

    public async Task<bool> UndoLastChangeAsync()
    {
        var operation = _undoService.Peek();
        if (operation is null)
        {
            return false;
        }

        var writes = new List<CalendarEvent>();
        var createOperations = new List<SyncCreateOperation>();
        var hardDeleteIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var snapshot in operation.BeforeEvents)
        {
            var current = await _repository.FindMasterByIdAsync(snapshot.Id);
            var destinationTombstone = CreateDestinationDeleteForSyncedMove(current, snapshot);
            if (destinationTombstone is not null)
            {
                writes.Add(destinationTombstone);
            }

            var restored = UndoService.Clone(snapshot);
            restored.IsDirty = true;
            restored.LastSyncedAt = null;
            writes.Add(restored);
            if (destinationTombstone is not null && !restored.IsDeleted && !restored.IsRecurrenceException)
            {
                restored.GoogleEventId = null;
                restored.LastSyncedGoogleEtag = null;
                writes[^1] = restored;
                createOperations.Add(SyncCreateOperation.CreatePending(
                    restored, JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(restored))));
            }
            foreach (var id in await FindUndoMoveTombstoneIdsAsync(restored))
            {
                hardDeleteIds.Add(id);
            }
        }

        var createdIdSet = operation.CreatedEventIds.ToHashSet(StringComparer.Ordinal);
        // Recurrence splits record the new parent before its children. Process in reverse
        // order so a synced occurrence is handled before its newly-created remote master.
        foreach (var createdId in operation.CreatedEventIds.Reverse())
        {
            var current = await _repository.FindMasterByIdAsync(createdId);
            if (current is null)
            {
                continue;
            }

            if (IsSyncedEditedOccurrence(current, createdIdSet))
            {
                var parent = await _repository.FindMasterByIdAsync(current.RecurringParentId);
                if (parent is null || current.OriginalStart is null)
                {
                    throw new InvalidOperationException(
                        "同期済みの繰り返し予定を安全に元へ戻せません。親系列を確認してから再実行してください。");
                }

                writes.Add(CreateRestoredOccurrenceFromMaster(current, parent));
                continue;
            }

            if (!current.IsDeleted && !string.IsNullOrWhiteSpace(current.GoogleEventId))
            {
                var tombstone = UndoService.Clone(current);
                tombstone.Id = Guid.NewGuid().ToString("N");
                tombstone.IsDeleted = true;
                tombstone.IsDirty = true;
                tombstone.LastSyncedAt = null;
                writes.Add(tombstone);
            }

            hardDeleteIds.Add(createdId);
        }

        await CalendarRepositoryAtomicWriter.SaveEventsAsync(
            _repository, writes, hardDeleteIds, createOperations: createOperations);
        if (_undoService.Consume(operation))
        {
            NotifyUndoStateChanged();
        }

        SelectedEvent = operation.BeforeEvents.Count == 1
            ? await _repository.FindMasterByIdAsync(operation.BeforeEvents[0].Id)
            : null;
        await RefreshCalendarAsync();
        Status = $"元に戻しました: {operation.Description}";
        await SyncAfterLocalChangeAsync();
        return true;
    }

    private static void ApplyBulkReminderUpdate(CalendarEvent calendarEvent, BulkEventUpdateRequest request)
    {
        var minutes = request.ReminderMinutesBeforeStart ?? calendarEvent.ReminderMinutesBeforeStart;
        var appEnabled = request.AppReminderEnabled ?? calendarEvent.IsAppReminderEnabled;
        var emailEnabled = request.GoogleEmailReminderEnabled ?? calendarEvent.IsGoogleEmailReminderEnabled;
        if (minutes is null || (!appEnabled && !emailEnabled))
        {
            calendarEvent.ReminderMinutesBeforeStart = null;
            calendarEvent.AppReminderMinutesBeforeStart = [];
            calendarEvent.GoogleEmailReminderMinutesBeforeStart = [];
            calendarEvent.IsAppReminderEnabled = false;
            calendarEvent.IsGoogleEmailReminderEnabled = false;
            calendarEvent.GoogleReminderMetadata = CreateCommonGoogleReminderMetadata(calendarEvent.GoogleReminderMetadata, [], []);
            return;
        }

        var appReminderMinutes = appEnabled ? CalendarEvent.NormalizeReminderMinutes([minutes.Value]) : [];
        var googleEmailReminderMinutes = emailEnabled ? CalendarEvent.NormalizeReminderMinutes([minutes.Value]) : [];
        calendarEvent.ReminderMinutesBeforeStart = appReminderMinutes.Count == 0 ? null : appReminderMinutes[0];
        calendarEvent.AppReminderMinutesBeforeStart = appReminderMinutes.ToList();
        calendarEvent.GoogleEmailReminderMinutesBeforeStart = googleEmailReminderMinutes.ToList();
        calendarEvent.IsAppReminderEnabled = appEnabled;
        calendarEvent.IsGoogleEmailReminderEnabled = emailEnabled;
        calendarEvent.GoogleReminderMetadata = CreateCommonGoogleReminderMetadata(
            calendarEvent.GoogleReminderMetadata,
            appReminderMinutes,
            googleEmailReminderMinutes);
    }

    private static bool HasBulkEditableChanges(CalendarEvent before, CalendarEvent after)
    {
        return !string.Equals(before.CalendarId, after.CalendarId, StringComparison.Ordinal)
            || !string.Equals(before.ColorId, after.ColorId, StringComparison.Ordinal)
            || before.IsAppReminderEnabled != after.IsAppReminderEnabled
            || before.IsGoogleEmailReminderEnabled != after.IsGoogleEmailReminderEnabled
            || !before.EffectiveAppReminderMinutesBeforeStart.SequenceEqual(after.EffectiveAppReminderMinutesBeforeStart)
            || !before.EffectiveGoogleEmailReminderMinutesBeforeStart.SequenceEqual(after.EffectiveGoogleEmailReminderMinutesBeforeStart);
    }

    private async Task<BulkOperationTargets> LoadBulkOperationTargetsAsync(IReadOnlyCollection<string> localIds)
    {
        var ids = localIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var events = new List<CalendarEvent>();
        var unsupportedRecurrenceCount = 0;
        var missingCount = 0;
        foreach (var id in ids)
        {
            if (await _repository.FindMasterByIdAsync(id) is { } calendarEvent)
            {
                if (calendarEvent.IsRecurringMaster)
                {
                    unsupportedRecurrenceCount++;
                }
                else
                {
                    events.Add(calendarEvent);
                }
                continue;
            }

            if (await IsGeneratedRecurrenceOccurrenceIdAsync(id))
            {
                unsupportedRecurrenceCount++;
            }
            else
            {
                missingCount++;
            }
        }

        return new BulkOperationTargets(ids.Length, events, unsupportedRecurrenceCount, missingCount);
    }

    private async Task<bool> IsGeneratedRecurrenceOccurrenceIdAsync(string id)
    {
        var separatorIndex = id.LastIndexOf('@');
        if (separatorIndex <= 0
            || separatorIndex >= id.Length - 1
            || !long.TryParse(id.AsSpan(separatorIndex + 1), out _))
        {
            return false;
        }

        var parentId = id[..separatorIndex];
        return await _repository.FindMasterByIdAsync(parentId) is { IsRecurringMaster: true };
    }

    private static BulkEventOperationResult CreateBulkOperationResult(
        BulkOperationTargets targets,
        int affectedCount,
        int todoReminderSkippedCount = 0,
        int unchangedCount = 0)
    {
        return new BulkEventOperationResult(
            targets.SelectedCount,
            affectedCount,
            targets.UnsupportedRecurrenceCount,
            targets.MissingCount,
            todoReminderSkippedCount,
            unchangedCount);
    }

    private static IReadOnlyList<CalendarEvent> PrepareCalendarMoveWrites(
        CalendarEvent candidate,
        CalendarEvent? original,
        ICollection<SyncCreateOperation>? createOperations = null)
    {
        if (original is null
            || string.IsNullOrWhiteSpace(original.GoogleEventId)
            || string.Equals(original.CalendarId, candidate.CalendarId, StringComparison.Ordinal))
        {
            return [candidate];
        }

        var tombstone = CloneEventForEditing(original);
        tombstone.Id = Guid.NewGuid().ToString("N");
        tombstone.IsDeleted = true;
        tombstone.IsDirty = true;
        tombstone.LastSyncedAt = null;

        candidate.GoogleEventId = null;
        candidate.LastSyncedGoogleEtag = null;
        candidate.LastSyncedAt = null;
        if (!candidate.IsRecurrenceException)
        {
            var payload = JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(candidate));
            createOperations?.Add(SyncCreateOperation.CreatePending(candidate, payload));
        }
        if (candidate.IsRecurrenceException)
        {
            // An occurrence cannot remain a recurrence exception after it is moved to
            // a different calendar from its parent series. Recreate it as a standalone
            // event in the destination calendar and delete the old remote occurrence.
            candidate.IsRecurrenceException = false;
            candidate.RecurringEventId = null;
            candidate.RecurringParentId = null;
            candidate.OriginalStart = null;
            candidate.RecurrenceJson = null;
        }

        return [tombstone, candidate];
    }

    private static CalendarEvent? CreateDestinationDeleteForSyncedMove(CalendarEvent? current, CalendarEvent before)
    {
        if (current is null
            || string.IsNullOrWhiteSpace(current.GoogleEventId)
            || string.Equals(current.CalendarId, before.CalendarId, StringComparison.Ordinal)
            || string.Equals(current.GoogleEventId, before.GoogleEventId, StringComparison.Ordinal))
        {
            return null;
        }

        var destinationTombstone = UndoService.Clone(current);
        destinationTombstone.Id = Guid.NewGuid().ToString("N");
        destinationTombstone.IsDeleted = true;
        destinationTombstone.IsDirty = true;
        destinationTombstone.LastSyncedAt = null;
        return destinationTombstone;
    }

    private static bool IsSyncedEditedOccurrence(CalendarEvent current, IReadOnlySet<string> createdIds)
    {
        return current.IsRecurrenceException
            && !current.IsDeleted
            && !string.IsNullOrWhiteSpace(current.GoogleEventId)
            && !string.IsNullOrWhiteSpace(current.RecurringParentId)
            && !createdIds.Contains(current.RecurringParentId);
    }

    private static CalendarEvent CreateRestoredOccurrenceFromMaster(CalendarEvent current, CalendarEvent parent)
    {
        var originalStart = current.OriginalStart!.Value;
        var restored = UndoService.Clone(parent);
        restored.Id = current.Id;
        restored.GoogleEventId = current.GoogleEventId;
        restored.LastSyncedGoogleEtag = current.LastSyncedGoogleEtag;
        restored.RecurringEventId = parent.GoogleEventId;
        restored.RecurringParentId = parent.Id;
        restored.OriginalStart = originalStart;
        restored.IsRecurrenceException = true;
        restored.IsGeneratedOccurrence = false;
        restored.RecurrenceJson = null;
        restored.Start = originalStart;
        restored.End = originalStart + (parent.End - parent.Start);
        restored.IsDeleted = false;
        restored.IsDirty = true;
        restored.LastSyncedAt = null;
        return restored;
    }

    private async Task<IReadOnlyList<string>> FindUndoMoveTombstoneIdsAsync(CalendarEvent restored)
    {
        if (string.IsNullOrWhiteSpace(restored.GoogleEventId))
        {
            return [];
        }

        var candidates = await _repository.LoadEventsAsync(
            restored.Start.AddDays(-1),
            restored.End.AddDays(1),
            includeDeleted: true);
        return candidates
            .Where(item =>
                item.Id != restored.Id
                && item.IsDeleted
                && string.Equals(item.CalendarId, restored.CalendarId, StringComparison.Ordinal)
                && string.Equals(item.GoogleEventId, restored.GoogleEventId, StringComparison.Ordinal))
            .Select(item => item.Id)
            .ToArray();
    }

    private void CaptureUndo(
        string description,
        IEnumerable<CalendarEvent?> beforeEvents,
        IEnumerable<string>? createdEventIds = null)
    {
        _undoService.Capture(description, beforeEvents, createdEventIds);
        NotifyUndoStateChanged();
    }

    private void NotifyUndoStateChanged()
    {
        OnPropertyChanged(nameof(CanUndoLastChange));
        OnPropertyChanged(nameof(UndoStatusText));
        UndoLastChangeCommand.RaiseCanExecuteChanged();
    }

    private sealed record BulkOperationTargets(
        int SelectedCount,
        IReadOnlyList<CalendarEvent> Events,
        int UnsupportedRecurrenceCount,
        int MissingCount);
}
