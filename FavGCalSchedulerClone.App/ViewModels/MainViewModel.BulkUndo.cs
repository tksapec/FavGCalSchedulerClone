using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using System.Text.Json;

namespace FavGCalSchedulerClone.App.ViewModels;

public sealed partial class MainViewModel
{
    internal Func<Task>? BeforeUndoAtomicSaveForTest { get; set; }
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
            var unsupportedMoves = 0;
            foreach (var calendarEvent in targets.Events)
            {
                if (calendarEvent.IsRecurrenceException && request.UpdatesCalendar
                    && !string.IsNullOrWhiteSpace(request.CalendarId)
                    && !string.Equals(calendarEvent.CalendarId, request.CalendarId, StringComparison.Ordinal))
                {
                    unsupportedMoves++;
                    continue;
                }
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

            var result = CreateBulkOperationResult(targets with { UnsupportedRecurrenceCount = targets.UnsupportedRecurrenceCount + unsupportedMoves }, updated, todoReminderSkipped, unchanged);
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

        var expectedUndoEvents = new Dictionary<string, CalendarEvent>(StringComparer.Ordinal);
        var expectedMissingIds = new HashSet<string>(StringComparer.Ordinal);
        void RememberExisting(CalendarEvent calendarEvent)
        {
            if (!expectedMissingIds.Contains(calendarEvent.Id))
                expectedUndoEvents.TryAdd(calendarEvent.Id, UndoService.Clone(calendarEvent));
        }

        async Task<CalendarEvent?> ReadUndoEventAsync(string? id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return null;

            var calendarEvent = await _repository.FindEventByIdAsync(id);
            if (calendarEvent is null)
            {
                if (!expectedUndoEvents.ContainsKey(id))
                    expectedMissingIds.Add(id);
            }
            else
            {
                RememberExisting(calendarEvent);
            }

            return calendarEvent;
        }

        var movedSeriesExceptions = new Dictionary<string, CalendarEvent[]>(StringComparer.Ordinal);
        var movedSeriesExceptionParents = new Dictionary<string, string>(StringComparer.Ordinal);
        var movedSeriesSourceTombstones = new List<string>();
        var expectedDeletedRemoteEventSets = new List<CalendarRepositoryAtomicWriter.ExpectedDeletedRemoteEventSet>();
        foreach (var masterSnapshot in operation.BeforeEvents.Where(item => item.IsRecurringMaster))
        {
            var currentMaster = await ReadUndoEventAsync(masterSnapshot.Id);
            if (currentMaster is null
                || string.Equals(currentMaster.CalendarId, masterSnapshot.CalendarId, StringComparison.Ordinal))
            {
                continue;
            }

            var exceptions = operation.BeforeEvents.Where(item => item.IsRecurrenceException
                && string.Equals(item.CalendarId, masterSnapshot.CalendarId, StringComparison.Ordinal)
                && (string.Equals(item.RecurringParentId, masterSnapshot.Id, StringComparison.Ordinal)
                    || !string.IsNullOrWhiteSpace(masterSnapshot.GoogleEventId)
                        && string.Equals(item.RecurringEventId, masterSnapshot.GoogleEventId, StringComparison.Ordinal)))
                .ToArray();
            if (exceptions.Length == 0)
            {
                continue;
            }

            if (currentMaster.IsDirty || string.IsNullOrWhiteSpace(currentMaster.GoogleEventId))
            {
                throw new InvalidOperationException("シリーズ移動の同期結果が未確定のため、例外予定を含む移動を元に戻せません。先に同期状態を解決してください。");
            }

            foreach (var exception in exceptions)
            {
                var currentException = await ReadUndoEventAsync(exception.Id);
                var wasRemoteException = !string.IsNullOrWhiteSpace(exception.GoogleEventId);
                if (exception.OriginalStart is null
                    || (wasRemoteException
                        ? currentException is null
                            || !currentException.IsDeleted
                            || currentException.IsDirty
                            || currentException.LastSyncedAt is null
                        : currentException is not null))
                {
                    throw new InvalidOperationException("シリーズ移動元の例外削除が未確定です。同期状態を解決してから元に戻してください。");
                }
            }

            if (!string.IsNullOrWhiteSpace(masterSnapshot.GoogleEventId))
            {
                var tombstones = await FindUndoMoveTombstonesAsync(masterSnapshot, expectedDeletedRemoteEventSets);
                var confirmedTombstone = false;
                foreach (var tombstone in tombstones)
                {
                    RememberExisting(tombstone);
                    if (tombstone is { IsDeleted: true, IsDirty: false, LastSyncedAt: not null })
                    {
                        confirmedTombstone = true;
                        movedSeriesSourceTombstones.Add(tombstone.Id);
                    }
                }

                if (!confirmedTombstone)
                {
                    throw new InvalidOperationException("シリーズ移動元の削除が未確定です。同期状態を解決してから元に戻してください。");
                }
            }

            foreach (var createdId in operation.CreatedEventIds)
            {
                var movedException = await ReadUndoEventAsync(createdId);
                if (movedException?.IsRecurrenceException != false
                    || !string.Equals(movedException.CalendarId, currentMaster.CalendarId, StringComparison.Ordinal)
                    || movedException.IsDirty
                    || string.IsNullOrWhiteSpace(movedException.GoogleEventId))
                {
                    throw new InvalidOperationException("移動先の例外作成が未確定です。同期状態を解決してから元に戻してください。");
                }
            }

            movedSeriesExceptions.Add(masterSnapshot.Id, exceptions);
            foreach (var exception in exceptions)
            {
                movedSeriesExceptionParents[exception.Id] = masterSnapshot.Id;
            }
        }

        var writes = new List<CalendarEvent>();
        var createOperations = new List<SyncCreateOperation>();
        var hardDeleteIds = new HashSet<string>(StringComparer.Ordinal);
        var clearRemoteLinkIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var snapshot in operation.BeforeEvents)
        {
            if (snapshot.IsRecurrenceException
                && movedSeriesExceptionParents.ContainsKey(snapshot.Id))
            {
                if (!string.IsNullOrWhiteSpace(snapshot.GoogleEventId))
                {
                    hardDeleteIds.Add(snapshot.Id);
                }
                if (snapshot.IsDeleted)
                {
                    continue;
                }

                var restoredException = UndoService.Clone(snapshot);
                restoredException.Id = Guid.NewGuid().ToString("N");
                restoredException.GoogleEventId = null;
                restoredException.LastSyncedGoogleEtag = null;
                restoredException.LastSyncedAt = null;
                restoredException.IsRecurrenceException = true;
                restoredException.RecurringParentId = movedSeriesExceptionParents[snapshot.Id];
                restoredException.RecurringEventId = null;
                restoredException.OriginalStart = snapshot.OriginalStart;
                restoredException.RecurrenceJson = null;
                restoredException.IsDeleted = false;
                restoredException.IsDirty = true;
                writes.Add(restoredException);
                continue;
            }

            var current = await ReadUndoEventAsync(snapshot.Id);
            var destinationTombstone = CreateDestinationDeleteForSyncedMove(current, snapshot);
            if (destinationTombstone is not null)
            {
                writes.Add(destinationTombstone);
            }

            var restored = UndoService.Clone(snapshot);
            if (snapshot.IsRecurrenceException
                && !string.IsNullOrWhiteSpace(snapshot.GoogleEventId)
                && current is { IsDeleted: true, IsDirty: false, LastSyncedAt: not null })
            {
                if (!string.Equals(snapshot.GoogleEventId, current.GoogleEventId, StringComparison.Ordinal)
                    || !string.Equals(snapshot.CalendarId, current.CalendarId, StringComparison.Ordinal)
                    || !string.Equals(snapshot.RecurringParentId, current.RecurringParentId, StringComparison.Ordinal)
                    || !string.Equals(snapshot.RecurringEventId, current.RecurringEventId, StringComparison.Ordinal)
                    || snapshot.OriginalStart != current.OriginalStart)
                {
                    throw new InvalidOperationException("元に戻す予定が変更されています。同期状態を確認してください。");
                }
                // The prior sync confirmed deletion of this remote exception. Undo must
                // resolve the occurrence from its restored master instead of updating
                // the now-stale Google event ID. Tell the atomic writer not to reattach it.
                restored.GoogleEventId = null;
                restored.LastSyncedGoogleEtag = null;
                clearRemoteLinkIds.Add(restored.Id);
            }

            if (movedSeriesExceptions.TryGetValue(snapshot.Id, out var seriesExceptions))
            {
                foreach (var exception in seriesExceptions)
                {
                    if (exception.IsDeleted)
                    {
                        restored.RecurrenceJson = RecurrenceRuleHelper.AddExDate(
                            restored.RecurrenceJson, exception.OriginalStart!.Value, restored.IsAllDay);
                    }
                    hardDeleteIds.Add(exception.Id);
                }
            }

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
            foreach (var tombstone in await FindUndoMoveTombstonesAsync(restored, expectedDeletedRemoteEventSets))
            {
                RememberExisting(tombstone);
                hardDeleteIds.Add(tombstone.Id);
            }
        }

        hardDeleteIds.UnionWith(movedSeriesSourceTombstones);

        var createdIdSet = operation.CreatedEventIds.ToHashSet(StringComparer.Ordinal);
        // Recurrence splits record the new parent before its children. Process in reverse
        // order so a synced occurrence is handled before its newly-created remote master.
        foreach (var createdId in operation.CreatedEventIds.Reverse())
        {
            var current = await ReadUndoEventAsync(createdId);
            if (current is null)
            {
                continue;
            }

            if (IsSyncedEditedOccurrence(current, createdIdSet))
            {
                var parent = await ReadUndoEventAsync(current.RecurringParentId);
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
                tombstone.IsDeleted = true;
                tombstone.IsDirty = true;
                tombstone.LastSyncedAt = null;
                writes.Add(tombstone);
                continue;
            }

            hardDeleteIds.Add(createdId);
        }

        foreach (var write in writes)
        {
            // Generated restore/tombstone IDs must still be unused at commit time.
            if (!expectedUndoEvents.ContainsKey(write.Id))
                expectedMissingIds.Add(write.Id);
        }
        foreach (var deleteId in hardDeleteIds)
        {
            if (!expectedUndoEvents.ContainsKey(deleteId) && !expectedMissingIds.Contains(deleteId))
                throw new InvalidOperationException("削除対象を確認できなくなったため、元に戻す処理を中止しました。再読み込みしてからやり直してください。");
        }

        if (BeforeUndoAtomicSaveForTest is { } beforeUndoAtomicSave) await beforeUndoAtomicSave();
        await CalendarRepositoryAtomicWriter.SaveEventsAsync(
            _repository, writes, hardDeleteIds, createOperations: createOperations,
            expectedEvents: expectedUndoEvents.Values.ToArray(), clearRemoteLinkIds: clearRemoteLinkIds,
            expectedMissingIds: expectedMissingIds.ToArray(),
            expectedDeletedRemoteEventSets: expectedDeletedRemoteEventSets);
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
            || string.Equals(original.CalendarId, candidate.CalendarId, StringComparison.Ordinal))
        {
            return [candidate];
        }

        if (string.IsNullOrWhiteSpace(original.GoogleEventId))
        {
            if (!candidate.IsRecurrenceException)
            {
                candidate.GoogleEventId = null;
                candidate.LastSyncedGoogleEtag = null;
                candidate.LastSyncedAt = null;
                createOperations?.Add(SyncCreateOperation.CreatePending(
                    candidate, JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(candidate))));
            }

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

    private async Task<IReadOnlyList<CalendarEvent>> FindUndoMoveTombstonesAsync(
        CalendarEvent restored,
        ICollection<CalendarRepositoryAtomicWriter.ExpectedDeletedRemoteEventSet> expectedSets)
    {
        if (string.IsNullOrWhiteSpace(restored.GoogleEventId))
        {
            return [];
        }

        var candidates = await _repository.LoadEventsAsync(
            restored.Start.AddDays(-1),
            restored.End.AddDays(1),
            includeDeleted: true);
        var matches = candidates
            .Where(item =>
                item.Id != restored.Id
                && item.IsDeleted
                && string.Equals(item.CalendarId, restored.CalendarId, StringComparison.Ordinal)
                && string.Equals(item.GoogleEventId, restored.GoogleEventId, StringComparison.Ordinal))
            .ToArray();
        expectedSets.Add(new CalendarRepositoryAtomicWriter.ExpectedDeletedRemoteEventSet(
            restored.CalendarId,
            restored.GoogleEventId,
            restored.Id,
            restored.Start.AddDays(-1).UtcTicks,
            restored.End.AddDays(1).UtcTicks,
            matches.Select(item => item.Id).ToArray()));
        return matches;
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
