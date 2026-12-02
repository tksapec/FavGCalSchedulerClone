using System.Globalization;
using System.Text;
using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.Core.Services;

/// <summary>Formats synchronization diagnostics for deliberate local or shared export.</summary>
public static class SyncDiagnosticExportFormatter
{
    public static string FormatShareSafeCsv(SyncDiagnosticsSnapshot diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var builder = new StringBuilder();
        builder.AppendLine("Record,Category,Operation,State,Date,HttpStatus,Count");
        AppendRow(builder, "SUMMARY", "Counts", "Dirty", "Total", string.Empty, string.Empty, diagnostics.DirtyCount.ToString(CultureInfo.InvariantCulture));
        AppendRow(builder, "SUMMARY", "Counts", "Failure", "Total", string.Empty, string.Empty, diagnostics.Failures.Count.ToString(CultureInfo.InvariantCulture));
        var unknownCount = diagnostics.CreateOperations.Count(item => item.State is "OutcomeUnknown" or "InFlight");
        var heldCount = diagnostics.CreateOperations.Count(item => item.State is "Held" or "Orphaned");
        AppendRow(builder, "SUMMARY", "Counts", "CreateOutcomeUnknown", "Total", string.Empty, string.Empty, unknownCount.ToString(CultureInfo.InvariantCulture));
        AppendRow(builder, "SUMMARY", "Counts", "CreateHeldOrOrphaned", "Total", string.Empty, string.Empty, heldCount.ToString(CultureInfo.InvariantCulture));

        var recordByLocalId = new Dictionary<string, string>(StringComparer.Ordinal);
        var nextRecord = 1;
        string AllocateRecord(string? localId)
        {
            if (!string.IsNullOrWhiteSpace(localId) && recordByLocalId.TryGetValue(localId, out var existing))
                return existing;
            var record = $"ITEM-{nextRecord++:D4}";
            if (!string.IsNullOrWhiteSpace(localId)) recordByLocalId[localId] = record;
            return record;
        }

        foreach (var item in diagnostics.DirtyItems)
        {
            var state = IsKnownCreateState(item.CreateOperationState) ? item.CreateOperationState! : "Other";
            AppendRow(builder, AllocateRecord(item.LocalId), SafeKind(item.Kind), SafeOperation(item.Operation), state,
                item.UpdatedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), string.Empty, string.Empty);
        }

        var failureIndex = 1;
        foreach (var failure in diagnostics.Failures)
        {
            var record = string.IsNullOrWhiteSpace(failure.LocalId)
                ? $"FAIL-{failureIndex++:D4}"
                : AllocateRecord(failure.LocalId);
            AppendRow(builder, record, SafeFailureCategory(failure.FailureCategory), SafeOperation(failure.Operation),
                SafeDirection(failure.Direction), failure.OccurredAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                SafeHttpStatus(failure.HttpStatusCode), string.Empty);
        }

        return builder.ToString();
    }

    public static string FormatPersonalCsv(SyncDiagnosticsSnapshot diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var builder = new StringBuilder();
        builder.AppendLine("Record,Kind,Operation,State,LocalId,CalendarId,Start,Title,GoogleEventId,UpdatedAt,HttpStatus");
        var recordByLocalId = new Dictionary<string, string>(StringComparer.Ordinal);
        var nextRecord = 1;
        string AllocateRecord(string? localId)
        {
            if (!string.IsNullOrWhiteSpace(localId) && recordByLocalId.TryGetValue(localId, out var existing))
                return existing;
            var record = $"ITEM-{nextRecord++:D4}";
            if (!string.IsNullOrWhiteSpace(localId)) recordByLocalId[localId] = record;
            return record;
        }

        foreach (var item in diagnostics.DirtyItems)
        {
            AppendRow(builder, AllocateRecord(item.LocalId), SafeKind(item.Kind), SafeOperation(item.Operation),
                IsKnownCreateState(item.CreateOperationState) ? item.CreateOperationState! : "Other", item.LocalId,
                item.CalendarId, item.Start.ToString("O", CultureInfo.InvariantCulture), item.Title,
                item.GoogleEventId, item.UpdatedAt.ToString("O", CultureInfo.InvariantCulture), string.Empty);
        }

        var failureIndex = 1;
        foreach (var failure in diagnostics.Failures)
        {
            AppendRow(builder,
                string.IsNullOrWhiteSpace(failure.LocalId) ? $"FAIL-{failureIndex++:D4}" : AllocateRecord(failure.LocalId),
                SafeKind(failure.Kind), SafeOperation(failure.Operation), SafeDirection(failure.Direction),
                failure.LocalId, failure.CalendarId, failure.Start.ToString("O", CultureInfo.InvariantCulture),
                failure.Title, failure.GoogleEventId, failure.OccurredAt.ToString("O", CultureInfo.InvariantCulture),
                SafeHttpStatus(failure.HttpStatusCode));
        }

        return builder.ToString();
    }

    public static string FormatShareSafeLog(SyncDiagnosticsSnapshot diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var unknown = diagnostics.CreateOperations?.Count(item => item.State is "OutcomeUnknown" or "InFlight") ?? 0;
        var held = diagnostics.CreateOperations?.Count(item => item.State is "Held" or "Orphaned") ?? 0;
        var builder = new StringBuilder();
        builder.AppendLine("Calendar sync diagnostics (share-safe)");
        builder.AppendLine($"DirtyCount={diagnostics.DirtyCount}");
        builder.AppendLine($"FailureCount={diagnostics.Failures.Count}");
        builder.AppendLine($"CreateOutcomeUnknownCount={unknown}");
        builder.AppendLine($"CreateHeldOrOrphanedCount={held}");
        builder.AppendLine($"DuplicateMappingGroupCount={diagnostics.DuplicateMappings?.Count ?? 0}");
        if (diagnostics.LastResult is { } last)
        {
            builder.AppendLine($"LastSyncDate={last.FinishedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
            builder.AppendLine($"LastSyncCounts=Pushed:{last.Pushed};Pulled:{last.Pulled};Skipped:{last.Skipped};Conflicts:{last.Conflicts};Failed:{last.Failed};Deleted:{last.Deleted};Recreated:{last.Recreated}");
        }
        return builder.ToString();
    }

    private static void AppendRow(StringBuilder builder, params string?[] cells) =>
        builder.AppendLine(string.Join(",", cells.Select(Csv)));

    private static string Csv(string? value)
    {
        value = FavGCalSchedulerClone.App.Services.CsvCellSanitizer.NeutralizeForSpreadsheet(value);
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string SafeKind(string value) => value switch
    {
        "予定" or "Schedule" => "予定",
        "ToDo" => "ToDo",
        "CreateRecovery" or "DataIntegrity" => "同期整合性",
        _ => "Other"
    };

    private static string SafeOperation(string? value) => value switch
    {
        "作成" or "Insert" or "Create" or "新規登録確認" or "新規予定の復旧" => "Create",
        "更新" or "Update" => "Update",
        "削除" or "Delete" => "Delete",
        "Sync" or "同期" => "Sync",
        _ => "Other"
    };

    private static string SafeDirection(string? value) => value switch
    {
        "Push" => "Push",
        "Pull" => "Pull",
        _ => "Other"
    };

    private static string SafeFailureCategory(string? value) => value switch
    {
        "AmbiguousCreate" => "AmbiguousCreate",
        "CreateRecovery" => "CreateRecovery",
        "DuplicateGoogleEventId" => "DuplicateMapping",
        "PreconditionFailed" => "PreconditionFailed",
        "ReminderMetadataRefresh" => "ReminderMetadataRefresh",
        "TodoReminderCleanup" => "TodoReminderCleanup",
        _ => "Other"
    };

    private static string SafeHttpStatus(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var status) && status is >= 100 and <= 599
            ? status.ToString(CultureInfo.InvariantCulture)
            : string.Empty;

    private static bool IsKnownCreateState(string? value) => value is "PendingBinding" or "Ready" or "InFlight"
        or "OutcomeUnknown" or "Confirmed" or "Held" or "Orphaned";
}
