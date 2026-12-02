namespace FavGCalSchedulerClone.App.Models;

public enum SyncCreateOperationState
{
    PendingBinding,
    Ready,
    InFlight,
    OutcomeUnknown,
    Confirmed,
    Held,
    Orphaned
}

public sealed record SyncCreateOperation(
    string OperationId,
    string Marker,
    string? AccountBindingId,
    string? CalendarId,
    string LocalEventId,
    long LocalRevisionUtcTicks,
    string? RemoteEventId,
    SyncCreateOperationState State,
    string PayloadJson,
    string? Diagnostic,
    long CreatedAtUtcTicks,
    long UpdatedAtUtcTicks)
{
    public string? LocalCalendarId { get; init; }
    public string? ReasonCode { get; init; }

    public static SyncCreateOperation CreatePending(CalendarEvent localEvent, string payloadJson, DateTimeOffset? createdAt = null)
    {
        ArgumentNullException.ThrowIfNull(localEvent);
        if (string.IsNullOrWhiteSpace(localEvent.Id) || !string.IsNullOrWhiteSpace(localEvent.GoogleEventId)
            || localEvent.IsDeleted || string.IsNullOrWhiteSpace(payloadJson))
        {
            throw new ArgumentException("A pending create requires a live local event without a remote ID and a payload.");
        }

        var now = createdAt ?? DateTimeOffset.UtcNow;
        return new SyncCreateOperation(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), null, null,
            localEvent.Id, localEvent.UpdatedAt.UtcTicks, null, SyncCreateOperationState.PendingBinding,
            payloadJson, null, now.UtcTicks, now.UtcTicks)
        {
            LocalCalendarId = localEvent.CalendarId
        };
    }
}

public sealed record SyncEventSnapshot(
    string LocalEventId,
    string AccountBindingId,
    string CalendarId,
    string RemoteEventId,
    string ETag,
    int SchemaVersion,
    string FieldsJson,
    long CapturedAtUtcTicks);
