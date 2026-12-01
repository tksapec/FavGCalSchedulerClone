using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.App.Repositories;

public interface ISyncOperationRepository
{
    Task SaveNewEventWithCreateOperationAsync(CalendarEvent calendarEvent, SyncCreateOperation operation);
    Task SaveLegacyEventWithCreateOperationAsync(CalendarEvent calendarEvent, SyncCreateOperation operation);
    Task<IReadOnlyList<SyncCreateOperation>> LoadSyncCreateOperationsAsync(string? localEventId = null);
    Task<bool> TryPrepareSyncCreateOperationAsync(SyncCreateOperation operation, long expectedUpdatedAtUtcTicks, long expectedLocalRevisionUtcTicks);
    Task<bool> CancelPendingSyncCreateOperationAsync(SyncCreateOperation operation, long expectedUpdatedAtUtcTicks);
    Task<bool> TryUpdateSyncCreateOperationAsync(SyncCreateOperation operation, long expectedUpdatedAtUtcTicks);
    Task<bool> CompleteSyncCreateOperationAsync(SyncCreateOperation operation, long expectedUpdatedAtUtcTicks, string etag);
    Task SaveSyncEventSnapshotAsync(SyncEventSnapshot snapshot);
    Task<SyncEventSnapshot?> FindSyncEventSnapshotAsync(string localEventId, string accountBindingId, string calendarId, string remoteEventId);
}
