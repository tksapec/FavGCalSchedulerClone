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

    private static ReminderDeliveryAttempt CreateAttempt(ReminderDeliveryAttemptState state) => new(
        "event:occurrence:10", "event:occurrence", "event", 42,
        "Synthetic", "2026/12/02 10:00", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow, 10, "primary", false, state, 7, DateTimeOffset.UtcNow, null);
}
