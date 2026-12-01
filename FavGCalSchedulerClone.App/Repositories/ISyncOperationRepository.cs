using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.App.Repositories;

public interface ISyncOperationRepository
{
    Task SaveNewEventWithCreateOperationAsync(CalendarEvent calendarEvent, SyncCreateOperation operation);
    Task<IReadOnlyList<SyncCreateOperation>> LoadSyncCreateOperationsAsync(string? localEventId = null);
    Task<bool> TryUpdateSyncCreateOperationAsync(SyncCreateOperation operation, long expectedUpdatedAtUtcTicks);
    Task SaveSyncEventSnapshotAsync(SyncEventSnapshot snapshot);
    Task<SyncEventSnapshot?> FindSyncEventSnapshotAsync(string localEventId, string accountBindingId, string calendarId, string remoteEventId);
}
