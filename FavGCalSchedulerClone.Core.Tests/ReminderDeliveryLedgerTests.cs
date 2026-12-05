using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class ReminderDeliveryLedgerTests
{
    [Fact]
    public void InterruptedAttempt_BecomesUnknownAndIsNeverAutomaticallyRedelivered()
    {
        var now = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var inFlight = CreateAttempt(ReminderDeliveryAttemptState.InFlight);

        var recovered = ReminderDeliveryLedger.RecoverInterruptedAttempt(inFlight, now);

        Assert.Equal(ReminderDeliveryAttemptState.OutcomeUnknown, recovered.State);
        Assert.True(ReminderDeliveryLedger.BlocksAutomaticDelivery(recovered));
        Assert.True(ReminderDeliveryLedger.CanRetryAfterExplicitApproval(recovered));
        Assert.Equal(7, recovered.AttemptCount);
    }

    [Theory]
    [InlineData(ReminderDeliveryAttemptState.Delivered, false, false)]
    [InlineData(ReminderDeliveryAttemptState.OutcomeUnknown, true, true)]
    [InlineData(ReminderDeliveryAttemptState.Failed, true, true)]
    [InlineData(ReminderDeliveryAttemptState.RetryScheduled, false, false)]
    public void RetryPolicy_RequiresApprovalForUncertainOutcomes(
        ReminderDeliveryAttemptState state,
        bool blocksAutomatic,
        bool userCanRetry)
    {
        var attempt = CreateAttempt(state);

        Assert.Equal(blocksAutomatic, ReminderDeliveryLedger.BlocksAutomaticDelivery(attempt));
        Assert.Equal(userCanRetry, ReminderDeliveryLedger.CanRetryAfterExplicitApproval(attempt));
    }

    [Fact]
    public void Validate_AcceptsWellFormedLedger()
    {
        var attempt = CreateAttempt(ReminderDeliveryAttemptState.InFlight);
        ReminderDeliveryLedger.Validate(new Dictionary<string, ReminderDeliveryAttempt>
        {
            [attempt.OccurrenceKey] = attempt
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Validate_RejectsNullOrMismatchedEntries(bool nullValue)
    {
        var attempt = CreateAttempt(ReminderDeliveryAttemptState.InFlight);
        var entries = new Dictionary<string, ReminderDeliveryAttempt>
        {
            [nullValue ? attempt.OccurrenceKey : "different-key"] = nullValue ? null! : attempt
        };

        Assert.Throws<InvalidDataException>(() => ReminderDeliveryLedger.Validate(entries));
    }

    [Fact]
    public void Validate_RejectsUndefinedStateAndInvalidTime()
    {
        var invalidState = CreateAttempt((ReminderDeliveryAttemptState)999);
        Assert.Throws<InvalidDataException>(() => ReminderDeliveryLedger.Validate(
            new Dictionary<string, ReminderDeliveryAttempt> { [invalidState.OccurrenceKey] = invalidState }));

        var invalidTime = CreateAttempt(ReminderDeliveryAttemptState.InFlight) with { RemindAt = default };
        Assert.Throws<InvalidDataException>(() => ReminderDeliveryLedger.Validate(
            new Dictionary<string, ReminderDeliveryAttempt> { [invalidTime.OccurrenceKey] = invalidTime }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_RejectsMissingRequiredIdentity(string eventId)
    {
        var attempt = CreateAttempt(ReminderDeliveryAttemptState.Delivered) with { EventId = eventId };

        Assert.Throws<InvalidDataException>(() => ReminderDeliveryLedger.Validate(
            new Dictionary<string, ReminderDeliveryAttempt> { [attempt.OccurrenceKey] = attempt }));
    }

    [Fact]
    public void Validate_RejectsAttemptCountBelowOne()
    {
        var attempt = CreateAttempt(ReminderDeliveryAttemptState.Delivered) with { AttemptCount = 0 };

        Assert.Throws<InvalidDataException>(() => ReminderDeliveryLedger.Validate(
            new Dictionary<string, ReminderDeliveryAttempt> { [attempt.OccurrenceKey] = attempt }));
    }

    [Fact]
    public void Validate_AcceptsLegacyRetryWithoutScheduledDeadline()
    {
        var attempt = CreateAttempt(ReminderDeliveryAttemptState.RetryScheduled) with { RetryScheduledUntil = null };

        ReminderDeliveryLedger.Validate(new Dictionary<string, ReminderDeliveryAttempt>
        {
            [attempt.OccurrenceKey] = attempt
        });
    }

    private static ReminderDeliveryAttempt CreateAttempt(ReminderDeliveryAttemptState state) => new(
        "event:occurrence:10", "event:occurrence", "event", 42,
        "Synthetic", "2026/12/02 10:00", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow, 10, "primary", false, state, 7, DateTimeOffset.UtcNow, null);
}
