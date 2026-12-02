using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.Application.Services;

/// <summary>Persistence surface required by the production reminder scheduler.</summary>
public interface IReminderRepository
{
    Task<IReadOnlyList<CalendarEvent>> LoadEventsAsync(
        DateTimeOffset start,
        DateTimeOffset end,
        bool includeDeleted = false,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? calendarIds = null);
    Task<CalendarEvent?> FindEventByIdAsync(string? id);
    Task<string?> LoadSettingValueAsync(string key);
    Task SaveSettingValueAsync(string key, string? value);
    Task SaveSettingValuesAsync(IReadOnlyDictionary<string, string?> values);
}
