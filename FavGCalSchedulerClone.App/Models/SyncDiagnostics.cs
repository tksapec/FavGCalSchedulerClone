namespace FavGCalSchedulerClone.App.Models;

public sealed record SyncResult(
    int Pushed,
    int Pulled,
    int Skipped,
    int Conflicts,
    int Failed,
    int Deleted,
    int Recreated,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    string Message)
{
    public static SyncResult Empty(string message) =>
        new(0, 0, 0, 0, 0, 0, 0, DateTimeOffset.Now, DateTimeOffset.Now, message);

    public string SummaryText =>
        $"送信 {Pushed} / 取得 {Pulled} / スキップ {Skipped} / 競合 {Conflicts} / 失敗 {Failed} / 削除 {Deleted} / 再作成 {Recreated}";
}

public sealed record SyncPreview(
    DateTimeOffset CreatedAt,
    IReadOnlyList<SyncPreviewItem> PushItems,
    IReadOnlyList<SyncPreviewItem> PullItems,
    IReadOnlyList<SyncPreviewItem> DeleteItems,
    IReadOnlyList<SyncPreviewItem> ConflictItems,
    IReadOnlyList<SyncPreviewItem> ErrorItems,
    IReadOnlyList<SyncCalendarDiagnostic> Calendars)
{
    public SyncConflictPolicy ConflictPolicy { get; init; } = SyncConflictPolicy.SkipLocalDirty;
    public string? AccountBindingId { get; init; }
    public IReadOnlyList<SyncConflictApprovalItem> UntrustedConflictApprovals { get; init; } = [];
    public int PushCount => PushItems.Count;
    public int PullCount => PullItems.Count;
    public int DeleteCount => DeleteItems.Count;
    public int ConflictCount => ConflictItems.Count;
    public int ErrorCount => ErrorItems.Count;

    /// <summary>Creates a one-use authorization for only the untrusted conflicts shown in this preview.</summary>
    internal SyncPreviewApproval CreateApproval() => new(
        AccountBindingId,
        ConflictPolicy,
        UntrustedConflictApprovals.ToArray());
}

public sealed record SyncConflictApprovalItem(
    string CalendarId,
    string LocalId,
    string GoogleEventId,
    string? RemoteETag,
    string LocalFingerprint);

public sealed class SyncPreviewApproval
{
    private int _consumed;

    internal SyncPreviewApproval(
        string? accountBindingId,
        SyncConflictPolicy conflictPolicy,
        IReadOnlyList<SyncConflictApprovalItem> items)
    {
        AccountBindingId = accountBindingId;
        ConflictPolicy = conflictPolicy;
        Items = Array.AsReadOnly(items.ToArray());
    }

    public string? AccountBindingId { get; }
    public SyncConflictPolicy ConflictPolicy { get; }
    public IReadOnlyList<SyncConflictApprovalItem> Items { get; }

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

public sealed record SyncPreviewItem(
    string CalendarId,
    string? LocalId,
    string? GoogleEventId,
    string Title,
    DateTimeOffset? Start,
    string Kind,
    string Detail,
    string? ChangeFields = null,
    IReadOnlyList<SyncFieldDiff>? FieldDiffs = null)
{
    public string ChangeFieldsText => Services.EventDirtyFieldTracker.ToDisplayText(ChangeFields);
}

public sealed record SyncFieldDiff(
    string FieldName,
    string DisplayName,
    string LocalValue,
    string GoogleValue,
    string Direction,
    bool IsDifferent);

public sealed record SyncCalendarDiagnostic(
    string CalendarId,
    bool HasSyncToken,
    int DirtyCount);

public sealed record SyncDirtyItem(
    string LocalId,
    string Kind,
    string CalendarId,
    DateTimeOffset Start,
    string Title,
    string Operation,
    string? GoogleEventId,
    DateTimeOffset UpdatedAt,
    string? FailureReason,
    string? ErrorMessage,
    string? ChangeFields = null,
    string? CreateOperationState = null,
    string? CreateOperationReason = null,
    string? StableRemoteId = null)
{
    public string ChangeFieldsText => Services.EventDirtyFieldTracker.ToDisplayText(ChangeFields);

    public SyncDirtyItem(
        string kind,
        string calendarId,
        DateTimeOffset start,
        string title,
        string operation,
        string? googleEventId,
        DateTimeOffset updatedAt)
        : this("", kind, calendarId, start, title, operation, googleEventId, updatedAt, null, null, null)
    {
    }
}

public sealed record CreateReconciliationPreview(
    string LocalEventId,
    string OperationId,
    string State,
    long OperationUpdatedAtUtcTicks,
    long CurrentLocalRevisionUtcTicks,
    string AccountBindingId,
    string CalendarId,
    string StableRemoteId,
    string Marker,
    string RemoteETag,
    string LocalTitle,
    string RemoteTitle,
    string LocalStart,
    string RemoteStart,
    bool CanConfirm,
    string Message);

public sealed record SyncFailureDiagnostic(
    DateTimeOffset OccurredAt,
    string Title,
    DateTimeOffset Start,
    string CalendarId,
    string LocalId,
    string? GoogleEventId,
    string Operation,
    string Kind,
    string FailureReason,
    string? HttpStatusCode,
    string? GoogleErrorMessage,
    string? ExceptionMessage,
    string Direction = "Push",
    bool SyncTokenPresent = false,
    string? PageToken = null,
    string? FailureCategory = null);

public sealed record SyncDiagnosticsSnapshot(
    SyncResult? LastResult,
    IReadOnlyList<SyncResult> History,
    IReadOnlyList<SyncCalendarDiagnostic> Calendars,
    int DirtyCount,
    IReadOnlyList<SyncDirtyItem> DirtyItems,
    IReadOnlyList<SyncFailureDiagnostic> Failures)
{
    public IReadOnlyList<SyncCreateOperationDiagnostic> CreateOperations { get; init; } = [];
    public IReadOnlyList<SyncDuplicateMappingDiagnostic> DuplicateMappings { get; init; } = [];
}

public sealed record SyncCreateOperationDiagnostic(
    string OperationId,
    string LocalEventId,
    string State,
    string? ReasonCode,
    string? Diagnostic,
    string LocalCalendarId,
    string? IntentCalendarId,
    string? RemoteEventId,
    string? AccountBindingId,
    DateTimeOffset UpdatedAt,
    int OperationCountForLocal,
    bool LocalEventExists,
    bool LocalIsDirty,
    bool LocalIsDeleted,
    string? LocalGoogleEventId,
    bool CanPreviewReconciliation,
    string ResolutionBlockReason)
{
    public string LocalRowStateText => !LocalEventExists ? "孤児 (予定なし)"
        : LocalIsDeleted ? "削除済み"
        : LocalIsDirty ? "未同期変更あり"
        : "ローカル行あり";
    public string ReasonText => !string.IsNullOrWhiteSpace(Diagnostic) ? Diagnostic!
        : !string.IsNullOrWhiteSpace(ReasonCode) ? ReasonCode!
        : ResolutionBlockReason;
}

public sealed record SyncDuplicateEventMapping(
    string CalendarId,
    string GoogleEventId,
    string LocalEventId,
    bool IsDeleted,
    bool IsDirty);

public sealed record SyncDuplicateMappingDiagnostic(
    string CalendarId,
    string RemoteEventId,
    IReadOnlyList<string> LocalEventIds,
    IReadOnlyList<string> OperationIds,
    bool IsEventMappingDuplicate,
    bool IsIntentMappingDuplicate)
{
    public string LocalEventIdsText => string.Join(", ", LocalEventIds);
    public string OperationIdsText => string.Join(", ", OperationIds);
    public string RelationText => string.Join(" / ", new[]
    {
        IsEventMappingDuplicate ? "予定ID重複" : null,
        IsIntentMappingDuplicate ? "intent重複" : null
    }.Where(value => value is not null));
}
