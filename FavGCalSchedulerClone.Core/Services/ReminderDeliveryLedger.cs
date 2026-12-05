namespace FavGCalSchedulerClone.Core.Services;

public enum ReminderDeliveryAttemptState
{
    InFlight,
    Delivered,
    OutcomeUnknown,
    Failed,
    RetryScheduled
}

public sealed record ReminderDeliveryAttempt(
    string OccurrenceKey,
    string EventId,
    string SourceEventId,
    long SourceRevisionUtcTicks,
    string Title,
    string DateDisplayText,
    DateTimeOffset RemindAt,
    DateTimeOffset EventStart,
    DateTimeOffset OccurrenceStart,
    int? ReminderMinutesBeforeStart,
    string CalendarId,
    bool IsTodoLike,
    ReminderDeliveryAttemptState State,
    int AttemptCount,
    DateTimeOffset UpdatedAt,
    string? LastError)
{
    /// <summary>
    /// Durable retry deadline for a snoozed delivery attempt. Older records may not
    /// contain this value; they can be recovered from the snooze settings or held.
    /// </summary>
    public DateTimeOffset? RetryScheduledUntil { get; init; }

    public string StateText => State switch
    {
        ReminderDeliveryAttemptState.InFlight => "処理中断・結果要確認",
        ReminderDeliveryAttemptState.Delivered => "通知済み",
        ReminderDeliveryAttemptState.OutcomeUnknown => "結果不明・自動再送保留",
        ReminderDeliveryAttemptState.Failed => "失敗・自動再送保留",
        ReminderDeliveryAttemptState.RetryScheduled => "再通知予約",
        _ => State.ToString()
    };

    public bool RequiresUserAction => State is ReminderDeliveryAttemptState.OutcomeUnknown or ReminderDeliveryAttemptState.Failed;
}

public static class ReminderDeliveryLedger
{
    public static void Validate(IReadOnlyDictionary<string, ReminderDeliveryAttempt> attempts)
    {
        foreach (var (key, attempt) in attempts)
        {
            if (string.IsNullOrWhiteSpace(key)
                || attempt is null
                || !string.Equals(key, attempt.OccurrenceKey, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(attempt.EventId)
                || string.IsNullOrWhiteSpace(attempt.SourceEventId)
                || string.IsNullOrWhiteSpace(attempt.CalendarId)
                || attempt.AttemptCount < 1
                || attempt.RemindAt == default
                || attempt.EventStart == default
                || attempt.OccurrenceStart == default
                || attempt.UpdatedAt == default
                || attempt.RetryScheduledUntil is { } retryScheduledUntil && retryScheduledUntil == default
                || !Enum.IsDefined(attempt.State))
            {
                throw new InvalidDataException("通知送達台帳に不正な識別子、時刻、試行回数または状態があります。");
            }
        }
    }

    public static ReminderDeliveryAttempt RecoverInterruptedAttempt(ReminderDeliveryAttempt attempt, DateTimeOffset now) =>
        attempt.State == ReminderDeliveryAttemptState.InFlight
            ? attempt with
            {
                State = ReminderDeliveryAttemptState.OutcomeUnknown,
                UpdatedAt = now,
                LastError = "前回の通知処理が完了する前にアプリが終了しました。重複を避けるため自動再送していません。"
            }
            : attempt;

    public static bool BlocksAutomaticDelivery(ReminderDeliveryAttempt attempt) =>
        attempt.State is ReminderDeliveryAttemptState.InFlight
            or ReminderDeliveryAttemptState.OutcomeUnknown
            or ReminderDeliveryAttemptState.Failed;

    public static bool CanRetryAfterExplicitApproval(ReminderDeliveryAttempt attempt) =>
        attempt.State is ReminderDeliveryAttemptState.OutcomeUnknown or ReminderDeliveryAttemptState.Failed;
}
