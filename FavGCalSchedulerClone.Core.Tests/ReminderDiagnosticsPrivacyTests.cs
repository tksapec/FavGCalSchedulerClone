using System.Text.Json;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class ReminderDiagnosticsPrivacyTests
{
    [Fact]
    public async Task ProductionReminderErrorsUseAllowlistedTextWhileLocalHistoryRetainsRequiredEventContext()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"reminder-privacy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var repository = new CalendarRepository(Path.Combine(directory, "calendar.db"));
            await repository.InitializeAsync();
            var now = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
            const string title = "TITLE_SENTINEL";
            const string body = "BODY_SENTINEL";
            const string email = "CALENDAR_EMAIL_SENTINEL@example.test";
            const string leaked = "TOKEN_SENTINEL C:\\PRIVATE_PATH_SENTINEL\\notify.wav\r\nEMAIL_SENTINEL@example.test BODY_SENTINEL";
            await repository.SaveEventAsync(new CalendarEvent
            {
                Id = "private-event-id",
                CalendarId = email,
                Title = title,
                Description = body,
                Start = now.AddMinutes(5),
                End = now.AddMinutes(65),
                ReminderMinutesBeforeStart = 5,
                AppReminderMinutesBeforeStart = [5],
                IsAppReminderEnabled = true
            });

            await using var service = new ReminderNotificationService(
                repository,
                new LeakingFailureNotifier(leaked),
                new FixedTimeProvider(now));
            await service.CheckDueRemindersAsync(now);

            var storedError = await repository.LoadSettingValueAsync("reminder:last-error");
            Assert.Equal(ReminderDiagnosticText.ForException(new InvalidOperationException()), storedError);
            Assert.DoesNotContain("SENTINEL", storedError ?? "", StringComparison.Ordinal);

            var attempts = JsonSerializer.Deserialize<Dictionary<string, ReminderDeliveryAttempt>>(
                (await repository.LoadSettingValueAsync("reminder:attempts"))!);
            var attempt = Assert.Single(attempts!).Value;
            Assert.Equal(title, attempt.Title);
            Assert.Equal(email, attempt.CalendarId);
            Assert.DoesNotContain("SENTINEL", attempt.LastError ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("\r", attempt.LastError ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("\n", attempt.LastError ?? "", StringComparison.Ordinal);

            var history = Assert.Single(await service.LoadHistoryAsync());
            Assert.Equal(title, history.Title);
            Assert.Equal(email, history.CalendarId);
            Assert.DoesNotContain("SENTINEL", history.DeliveryError ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("SENTINEL", history.SoundError ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("SENTINEL", history.ToastStatus ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("BODY_SENTINEL", await repository.LoadSettingValueAsync("reminder:diagnostics") ?? "", StringComparison.Ordinal);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LegacyFreeFormErrorsAreMaskedOnReadWithoutDeletingHistoryOrChangingStoredRows()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"reminder-legacy-privacy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var repository = new CalendarRepository(Path.Combine(directory, "calendar.db"));
            await repository.InitializeAsync();
            const string legacyLeak = "old title/body/token/path/email\r\nLEGACY_SENTINEL";
            var historyItem = new ReminderHistoryItem
            {
                EventId = "legacy-event",
                OccurrenceKey = "legacy-occurrence",
                Title = "Retained local title",
                DeliveryError = legacyLeak,
                SoundStatus = ReminderSoundStatus.Failed,
                SoundError = legacyLeak,
                ToastStatus = legacyLeak
            };
            await repository.SaveSettingValueAsync("reminder:history", JsonSerializer.Serialize(new[] { historyItem }));
            await repository.SaveSettingValueAsync("reminder:diagnostics", JsonSerializer.Serialize(new ReminderMonitoringSnapshot(
                false, null, null, null, 1, 1, 1, 0, 1, 0, 0, 0, 0, 0, legacyLeak,
                [new ReminderCandidateDiagnostic("legacy-event", "Retained local title", "legacy-occurrence", 5,
                    DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, false, false, null, "not due", ErrorMessage: legacyLeak)])));

            await using var service = new ReminderNotificationService(repository);
            var diagnostics = await service.LoadDiagnosticsAsync();
            var loadedHistory = Assert.Single(await service.LoadHistoryAsync());
            var storedHistory = await repository.LoadSettingValueAsync("reminder:history");

            Assert.DoesNotContain("LEGACY_SENTINEL", diagnostics.LastError ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("LEGACY_SENTINEL", diagnostics.Candidates.Single().ErrorMessage ?? "", StringComparison.Ordinal);
            Assert.Equal("Retained local title", loadedHistory.Title);
            Assert.DoesNotContain("LEGACY_SENTINEL", loadedHistory.DeliveryError ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("LEGACY_SENTINEL", loadedHistory.SoundError ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("LEGACY_SENTINEL", loadedHistory.ToastStatus ?? "", StringComparison.Ordinal);
            Assert.Contains("LEGACY_SENTINEL", storedHistory, StringComparison.Ordinal);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class LeakingFailureNotifier(string sensitiveText) : IReminderNotifier, IReminderNotifierMetadata
    {
        public string DeliveryMethodName => "SyntheticNotifier";
        public bool UsedMessageBoxFallback => false;
        public MessageBoxNotificationRole MessageBoxRole => MessageBoxNotificationRole.None;
        public bool ToastVerified => false;
        public string? ToastStatus => sensitiveText;
        public ReminderSoundStatus SoundStatus => ReminderSoundStatus.Failed;
        public string? SoundError => sensitiveText;

        public Task ShowAsync(ReminderNotification notification, CancellationToken cancellationToken = default) =>
            Task.FromException(new InvalidOperationException(sensitiveText));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
