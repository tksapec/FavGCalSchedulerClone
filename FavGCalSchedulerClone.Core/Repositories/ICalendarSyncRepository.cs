using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.App.Repositories;

public interface ICalendarSyncRepository : IEventRepository, ISettingsRepository, ISyncStateRepository, ISyncOperationRepository
{
    Task<CalendarEvent?> FindEventByIdAsync(string? id);
    Task<bool> UpdateGoogleReminderMetadataAsync(string calendarId, string? googleEventId, int? reminderMinutesBeforeStart,
        IReadOnlyList<int> appReminderMinutes, IReadOnlyList<int> googleEmailReminderMinutes, GoogleReminderMetadata? metadata);
    Task<bool> TryUpsertSyncedEventAsync(CalendarEvent calendarEvent, CalendarEvent? plannedLocalEvent, SyncEventSnapshot? snapshot = null);
    Task<bool> TryHardDeleteEventAsync(CalendarEvent plannedEvent);
    Task<IReadOnlyList<string>> LoadDuplicateGoogleEventIdsAsync(IReadOnlyCollection<string> calendarIds);
    Task<IReadOnlyList<SyncDuplicateEventMapping>> LoadGoogleEventMappingsAsync(IReadOnlyCollection<string> calendarIds);
}
