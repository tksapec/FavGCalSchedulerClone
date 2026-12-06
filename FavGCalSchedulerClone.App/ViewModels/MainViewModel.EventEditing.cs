using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FavGCalSchedulerClone.App.Commands;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using Microsoft.Win32;

namespace FavGCalSchedulerClone.App.ViewModels;

public sealed partial class MainViewModel
{

    public void NewEvent()
    {
        BeginNewEvent(SelectedDay?.Date ?? DateTime.Today);
    }

    public void CopySelectedEventLabel()
    {
        if (SelectedEvent is null)
        {
            return;
        }

        _labelClipboard = new LabelClipboardItem(CloneEventForEditing(SelectedEvent), Cut: false);
        OnPropertyChanged(nameof(CanPasteEventLabel));
    }

    public void CutSelectedEventLabel()
    {
        if (!CanCutSelectedEventLabel || SelectedEvent is null)
        {
            return;
        }

        _labelClipboard = new LabelClipboardItem(CloneEventForEditing(SelectedEvent), Cut: true);
        OnPropertyChanged(nameof(CanPasteEventLabel));
    }

    public async Task<bool> PasteEventLabelAsync(DateTime targetDate)
    {
        if (_labelClipboard is not { } clipboard)
        {
            return false;
        }

        if (clipboard.Cut)
        {
            var currentSource = await _repository.FindEventByIdAsync(clipboard.Event.Id);
            if (currentSource is null || currentSource.IsDeleted)
            {
                Status = "切り取り元の予定が見つからないため貼り付けできません。";
                return false;
            }

            // The user may edit, move, or sync the event after cutting it. Use the
            // current stored row so the destination and remote Google identity are
            // not replaced by an old clipboard snapshot.
            clipboard = clipboard with { Event = currentSource };
            _labelClipboard = clipboard;
        }

        var pasted = CloneEventAsNewLocalEvent(clipboard.Event);
        var dayShift = (targetDate.Date - clipboard.Event.Start.Date).Days;
        pasted.Start = pasted.Start.AddDays(dayShift);
        pasted.End = pasted.End.AddDays(dayShift);
        NormalizeTimedEventTimeZoneOffsets(pasted);

        if (clipboard.Cut)
        {
            var sourceSnapshot = UndoService.Clone(clipboard.Event);
            var source = CloneEventForEditing(clipboard.Event);
            source.IsDeleted = true;
            source.IsDirty = true;
            var intent = SyncCreateOperation.CreatePending(pasted,
                JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(pasted)));
            await CalendarRepositoryAtomicWriter.SaveEventsAsync(_repository, [pasted, source],
                createOperations: [intent]);
            CaptureUndo("予定移動", [sourceSnapshot], [pasted.Id]);
            _labelClipboard = null;
            OnPropertyChanged(nameof(CanPasteEventLabel));
        }
        else
        {
            await _repository.SaveNewEventWithCreateOperationAsync(pasted,
                SyncCreateOperation.CreatePending(pasted, JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(pasted))));
            CaptureUndo("予定貼り付け", [], [pasted.Id]);
        }

        _pendingSelectedDate = targetDate.Date;
        SelectedEvent = pasted;
        await RefreshCalendarAsync();
        await SyncAfterLocalChangeAsync();
        return true;
    }

    public void BeginNewEvent(DateTime date, DateTime? now = null)
    {
        SelectedEvent = null;
        EditorStartOffsetChoice = null;
        EditorEndOffsetChoice = null;
        Title = _settings.ReuseLastScheduleInput ? _scheduleTitleHistory.FirstOrDefault() ?? "" : "";
        Description = "";
        Location = _settings.ReuseLastScheduleInput ? _scheduleLocationHistory.FirstOrDefault() ?? "" : "";
        var referenceNow = now ?? DateTime.Now;
        var defaults = NewScheduleTimeDefaults.Create(referenceNow);
        var dayOffset = (defaults.Start.Date - referenceNow.Date).Days;
        StartDate = date.Date.AddDays(dayOffset);
        EndDate = date.Date.AddDays((defaults.End.Date - referenceNow.Date).Days);
        StartTime = defaults.Start.ToString("HH:mm", CultureInfo.InvariantCulture);
        EndTime = defaults.End.ToString("HH:mm", CultureInfo.InvariantCulture);
        IsAllDay = false;
        ReminderMinutesBeforeStart = _settings.DefaultScheduleReminderMinutes;
        AppReminderMinutesBeforeStart = _settings.DefaultScheduleReminderMinutes is int defaultMinutes ? [defaultMinutes] : [];
        GoogleEmailReminderMinutesBeforeStart = [];
        IsAppReminderEnabled = _settings.DefaultScheduleReminderMinutes is not null;
        IsGoogleEmailReminderEnabled = false;
        EditorColorId = null;
        Status = "新しいスケジュールを入力してください。";
    }

    public async Task SaveCurrentEventAsync(RecurrenceEditScope? recurrenceScope = null)
    {
        var wasNew = SelectedEvent is null;
        await SaveEventWithRecurrenceAsync(recurrenceScope);
        if (wasNew && SelectedEvent is { IsDeleted: false } created)
        {
            CaptureUndo("予定追加", [], [created.Id]);
        }
    }

    public async Task DeleteSelectedEventAsync(RecurrenceEditScope? recurrenceScope = null)
    {
        await DeleteEventWithRecurrenceAsync(recurrenceScope);
    }

    public async Task<CalendarEvent?> FindEventByIdAsync(string localId)
    {
        return await _repository.FindEventByIdAsync(localId);
    }

    private void LoadEditor(CalendarEvent? calendarEvent)
    {
        if (calendarEvent is null)
        {
            return;
        }

        EditorCalendarId = calendarEvent.CalendarId;
        Title = calendarEvent.Title;
        Description = calendarEvent.Description ?? "";
        Location = calendarEvent.Location ?? "";
        StartDate = calendarEvent.Start.Date;
        EndDate = calendarEvent.IsAllDay ? calendarEvent.End.Date.AddDays(-1) : calendarEvent.End.Date;
        StartTime = calendarEvent.Start.ToString("HH:mm", CultureInfo.InvariantCulture);
        EndTime = calendarEvent.End.ToString("HH:mm", CultureInfo.InvariantCulture);
        IsAllDay = calendarEvent.IsAllDay;
        ReminderMinutesBeforeStart = calendarEvent.ReminderMinutesBeforeStart;
        AppReminderMinutesBeforeStart = calendarEvent.EffectiveAppReminderMinutesBeforeStart;
        GoogleEmailReminderMinutesBeforeStart = calendarEvent.EffectiveGoogleEmailReminderMinutesBeforeStart;
        IsAppReminderEnabled = calendarEvent.IsAppReminderEnabled;
        IsGoogleEmailReminderEnabled = calendarEvent.IsGoogleEmailReminderEnabled;
        EditorColorId = calendarEvent.ColorId;
    }

    private async Task SaveEventWithCalendarMoveAsync(CalendarEvent candidate, CalendarEvent? original)
    {
        NormalizeTimedEventTimeZoneOffsets(candidate);
        if (original is null && !candidate.IsRecurrenceException)
        {
            var payload = JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(candidate));
            await _repository.SaveNewEventWithCreateOperationAsync(
                candidate,
                SyncCreateOperation.CreatePending(candidate, payload));
            return;
        }

        var createOperations = new List<SyncCreateOperation>();
        var writes = PrepareCalendarMoveWrites(candidate, original, createOperations);
        await CalendarRepositoryAtomicWriter.SaveEventsAsync(
            _repository,
            writes,
            createOperations: createOperations);
    }

    private static void NormalizeTimedEventTimeZoneOffsets(CalendarEvent calendarEvent)
    {
        if (calendarEvent.IsAllDay)
        {
            return;
        }

        if (!GoogleCalendarTimeZone.TryCreateDateTimeOffset(
                calendarEvent.Start.DateTime,
                calendarEvent.StartTimeZoneId,
                calendarEvent.Start.Offset,
                out var normalizedStart)
            || !GoogleCalendarTimeZone.TryCreateDateTimeOffset(
                calendarEvent.End.DateTime,
                calendarEvent.EndTimeZoneId ?? calendarEvent.StartTimeZoneId,
                calendarEvent.End.Offset,
                out var normalizedEnd))
        {
            throw new InvalidOperationException("予定のタイムゾーンで移動後の日時を解釈できません。DST切替時刻を確認してください。");
        }

        calendarEvent.Start = normalizedStart;
        calendarEvent.End = normalizedEnd;
    }

    private CalendarEvent? BuildEditedEventAsync(bool allowUnchanged = false)
    {
        if (string.IsNullOrWhiteSpace(Title))
        {
            Status = "件名を入力してください。";
            return null;
        }

        var calendarEvent = SelectedEvent is null
            ? new CalendarEvent()
            : CloneEventForEditing(SelectedEvent);
        calendarEvent.Title = Title.Trim();
        calendarEvent.Description = string.IsNullOrWhiteSpace(Description) ? null : Description;
        calendarEvent.Location = string.IsNullOrWhiteSpace(Location) ? null : Location.Trim();
        calendarEvent.CalendarId = ResolveEditorCalendarId();
        calendarEvent.IsAllDay = IsAllDay;
        if (SelectedEvent is null && !IsAllDay)
        {
            calendarEvent.StartTimeZoneId = GoogleCalendarTimeZone.LocalIanaId;
            calendarEvent.EndTimeZoneId = calendarEvent.StartTimeZoneId;
        }

        var appReminderMinutes = IsAppReminderEnabled
            ? CalendarEvent.NormalizeReminderMinutes(AppReminderMinutesBeforeStart.Count > 0 ? AppReminderMinutesBeforeStart : ReminderMinutesBeforeStart is int appMinutes ? [appMinutes] : [])
            : [];
        var googleEmailReminderMinutes = IsGoogleEmailReminderEnabled
            ? CalendarEvent.NormalizeReminderMinutes(GoogleEmailReminderMinutesBeforeStart.Count > 0 ? GoogleEmailReminderMinutesBeforeStart : ReminderMinutesBeforeStart is int emailMinutes ? [emailMinutes] : [])
            : [];
        var reminderMinutes = appReminderMinutes.Count == 0 ? null : (int?)appReminderMinutes[0];
        var reminderSettingsChanged = SelectedEvent is null
            || !SelectedEvent.EffectiveAppReminderMinutesBeforeStart.SequenceEqual(appReminderMinutes)
            || !SelectedEvent.EffectiveGoogleEmailReminderMinutesBeforeStart.SequenceEqual(googleEmailReminderMinutes)
            || SelectedEvent.IsAppReminderEnabled != (appReminderMinutes.Count > 0)
            || SelectedEvent.IsGoogleEmailReminderEnabled != (googleEmailReminderMinutes.Count > 0);
        calendarEvent.ReminderMinutesBeforeStart = reminderMinutes;
        calendarEvent.AppReminderMinutesBeforeStart = appReminderMinutes.ToList();
        calendarEvent.GoogleEmailReminderMinutesBeforeStart = googleEmailReminderMinutes.ToList();
        calendarEvent.IsAppReminderEnabled = appReminderMinutes.Count > 0;
        calendarEvent.IsGoogleEmailReminderEnabled = googleEmailReminderMinutes.Count > 0;
        if (reminderSettingsChanged)
        {
            calendarEvent.GoogleReminderMetadata = CreateCommonGoogleReminderMetadata(calendarEvent.GoogleReminderMetadata, appReminderMinutes, googleEmailReminderMinutes);
        }
        calendarEvent.ColorId = EditorColorId;
        calendarEvent.IsDirty = true;
        calendarEvent.IsDeleted = false;

        if (IsAllDay)
        {
            if (EndDate.Date < StartDate.Date)
            {
                Status = "終了日は開始日以降にしてください。";
                return null;
            }

            if (SelectedEvent is { IsAllDay: true } originalAllDay
                && StartDate.Date == originalAllDay.Start.Date
                && EndDate.Date == originalAllDay.End.Date.AddDays(-1))
            {
                calendarEvent.Start = originalAllDay.Start;
                calendarEvent.End = originalAllDay.End;
            }
            else
            {
                calendarEvent.Start = new DateTimeOffset(StartDate.Date);
                calendarEvent.End = new DateTimeOffset(EndDate.Date.AddDays(1));
            }
        }
        else
        {
            if (!TryParseEditorTime(StartTime, out var startTime) || !TryParseEditorTime(EndTime, out var endTime))
            {
                Status = "時刻は HH:mm 形式、または4桁数字(例: 0900, 1234)で入力してください。";
                return null;
            }

            if (SelectedEvent is { IsAllDay: false } originalTimed
                && StartDate.Date == originalTimed.Start.Date
                && EndDate.Date == originalTimed.End.Date
                && startTime == originalTimed.Start.TimeOfDay
                && endTime == originalTimed.End.TimeOfDay)
            {
                // Editor fields contain wall-clock values only. Preserve the original offsets
                // when those fields were not edited so a UTC CI host cannot shift the instant.
                calendarEvent.Start = originalTimed.Start;
                calendarEvent.End = originalTimed.End;
            }
            else
            {
                var startWallClock = StartDate.Date.Add(startTime);
                var endWallClock = EndDate.Date.Add(endTime);
                if (!GoogleCalendarTimeZone.TryCreateDateTimeOffset(
                        startWallClock,
                        calendarEvent.StartTimeZoneId,
                        EditorStartOffsetChoice ?? SelectedEvent?.Start.Offset,
                        out var editedStart)
                    || !GoogleCalendarTimeZone.TryCreateDateTimeOffset(
                        endWallClock,
                        calendarEvent.EndTimeZoneId ?? calendarEvent.StartTimeZoneId,
                        EditorEndOffsetChoice ?? SelectedEvent?.End.Offset,
                        out var editedEnd))
                {
                    Status = "予定のタイムゾーンで日時を解釈できません。タイムゾーンまたはDST切替時刻を確認してください。";
                    return null;
                }

                calendarEvent.Start = editedStart;
                calendarEvent.End = editedEnd;
            }
            if (calendarEvent.End <= calendarEvent.Start)
            {
                Status = "終了日時は開始日時より後にしてください。";
                return null;
            }
        }

        if (!allowUnchanged
            && SelectedEvent is not null
            && !EventDirtyFieldTracker.HasChanges(SelectedEvent, calendarEvent))
        {
            Status = "予定に変更はありません。";
            return null;
        }

        return calendarEvent;
    }

    internal static CalendarEvent CloneEventForEditing(CalendarEvent source)
    {
        return new CalendarEvent
        {
            Id = source.Id,
            GoogleEventId = source.GoogleEventId,
            LastSyncedGoogleEtag = source.LastSyncedGoogleEtag,
            RecurringEventId = source.RecurringEventId,
            RecurringParentId = source.RecurringParentId,
            OriginalStart = source.OriginalStart,
            IsRecurrenceException = source.IsRecurrenceException,
            CalendarId = source.CalendarId,
            Title = source.Title,
            Description = source.Description,
            Location = source.Location,
            Start = source.Start,
            End = source.End,
            StartTimeZoneId = source.StartTimeZoneId,
            EndTimeZoneId = source.EndTimeZoneId,
            IsAllDay = source.IsAllDay,
            ColorId = source.ColorId,
            ReminderMinutesBeforeStart = source.ReminderMinutesBeforeStart,
            AppReminderEnabled = source.AppReminderEnabled,
            GoogleEmailReminderEnabled = source.GoogleEmailReminderEnabled,
            GoogleReminderMetadata = source.GoogleReminderMetadata?.Clone(),
            RecurrenceJson = source.RecurrenceJson,
            IsDeleted = source.IsDeleted,
            UpdatedAt = source.UpdatedAt,
            LastSyncedAt = source.LastSyncedAt,
            IsDirty = source.IsDirty,
            DirtyFields = source.DirtyFields,
            IsTodoLike = source.IsTodoLike,
            DisplayColor = source.DisplayColor,
            DisplayForegroundColor = source.DisplayForegroundColor,
            AppReminderMinutesBeforeStart = [.. source.AppReminderMinutesBeforeStart],
            GoogleEmailReminderMinutesBeforeStart = [.. source.GoogleEmailReminderMinutesBeforeStart],
            IsGeneratedOccurrence = source.IsGeneratedOccurrence
        };
    }

    private static GoogleReminderMetadata? CreateCommonGoogleReminderMetadata(
        GoogleReminderMetadata? existing,
        IReadOnlyList<int> appReminderMinutes,
        IReadOnlyList<int> googleEmailReminderMinutes)
    {
        if (existing is null)
        {
            return null;
        }

        var metadata = new GoogleReminderMetadata
        {
            UseDefault = false,
            Source = "explicit",
            AdoptedReminderMinutes = appReminderMinutes.Count == 0 ? null : appReminderMinutes[0],
            AdoptedReminderMethod = appReminderMinutes.Count == 0 ? null : "popup"
        };
        foreach (var minutes in appReminderMinutes)
        {
            metadata.PopupMinutes.Add(minutes);
        }

        foreach (var minutes in googleEmailReminderMinutes)
        {
            metadata.EmailMinutes.Add(minutes);
        }

        return metadata;
    }

    private static CalendarEvent CloneEventAsNewLocalEvent(CalendarEvent source)
    {
        var clone = CloneEventForEditing(source);
        clone.Id = Guid.NewGuid().ToString("N");
        clone.GoogleEventId = null;
        clone.LastSyncedGoogleEtag = null;
        clone.RecurringEventId = null;
        clone.RecurringParentId = null;
        clone.OriginalStart = null;
        clone.IsRecurrenceException = false;
        clone.RecurrenceJson = null;
        clone.IsDeleted = false;
        clone.IsDirty = true;
        clone.LastSyncedAt = null;
        clone.IsGeneratedOccurrence = false;
        return clone;
    }

    public static bool TryParseEditorTime(string? value, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length == 4 && trimmed.All(char.IsDigit))
        {
            var hour = int.Parse(trimmed[..2], CultureInfo.InvariantCulture);
            var minute = int.Parse(trimmed[2..], CultureInfo.InvariantCulture);
            if (hour is >= 0 and <= 23 && minute is >= 0 and <= 59)
            {
                time = new TimeSpan(hour, minute, 0);
                return true;
            }

            return false;
        }

        return TimeSpan.TryParseExact(
            trimmed,
            ["h\\:mm", "hh\\:mm"],
            CultureInfo.InvariantCulture,
            out time)
            && time.Days == 0
            && time.Hours is >= 0 and <= 23
            && time.Minutes is >= 0 and <= 59
            && time.Seconds == 0;
    }

    private string ResolveEditorCalendarId()
    {
        if (SelectedEvent is not null
            && string.Equals(EditorCalendarId, SelectedEvent.CalendarId, StringComparison.Ordinal))
        {
            return SelectedEvent.CalendarId;
        }

        if (AvailableCalendars.Any(item => item.Id == EditorCalendarId))
        {
            return EditorCalendarId;
        }

        if (AvailableCalendars.Any(item => item.IsSelected))
        {
            return AvailableCalendars.First(item => item.IsSelected).Id;
        }

        if (AvailableCalendars.Count > 0)
        {
            return AvailableCalendars[0].Id;
        }

        return string.IsNullOrWhiteSpace(_settings.ActiveCalendarId) ? GoogleCalendarDefaults.PrimaryCalendarId : _settings.ActiveCalendarId;
    }
}
