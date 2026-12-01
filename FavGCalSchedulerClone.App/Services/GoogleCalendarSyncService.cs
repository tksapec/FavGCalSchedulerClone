using FavGCalSchedulerClone.App.Repositories;
using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.App.Services;

/// <summary>Windows composition-compatible facade preserving the existing service API.</summary>
public sealed class GoogleCalendarSyncService : GoogleCalendarSyncEngine
{
    public GoogleCalendarSyncService(CalendarRepository repository)
        : this(repository, new GoogleCalendarApi()) { }

    public GoogleCalendarSyncService(CalendarRepository repository, IGoogleCalendarApi googleCalendarApi, IAppLogger? logger = null)
        : base(repository, googleCalendarApi, logger) { }
}
