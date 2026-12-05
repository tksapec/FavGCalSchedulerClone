using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class ProductionReminderServiceTests
{
    private readonly ITestOutputHelper _output;

    public ProductionReminderServiceTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task ProductionService_DeliversOnceAndPersistsDeliveredLedger()
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now);
            var notifier = new RecordingNotifier();
            await using var service = new ReminderNotificationService(repository, notifier);

            await service.CheckDueRemindersAsync(now);
            await service.CheckDueRemindersAsync(now.AddSeconds(5));

            Assert.Equal(1, notifier.Count);
            var attempts = JsonSerializer.Deserialize<Dictionary<string, ReminderDeliveryAttempt>>(
                (await repository.LoadSettingValueAsync("reminder:attempts"))!);
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, Assert.Single(attempts!).Value.State);
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Fact]
    public async Task ProductionService_CancellationDuringLoadDoesNotDeliverAndNextCheckCanRecover()
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now);
            using var cancellation = new CancellationTokenSource();
            var cancellingRepository = new CancelAfterEventsLoaded(repository, cancellation);
            var notifier = new RecordingNotifier();
            await using var service = new ReminderNotificationService(cancellingRepository, notifier);

            await service.CheckDueRemindersAsync(now, cancellation.Token);

            Assert.Equal(cancellation.Token, cancellingRepository.ObservedToken);
            Assert.True(cancellation.IsCancellationRequested);
            Assert.Equal(0, notifier.Count);

            await service.CheckDueRemindersAsync(now.AddSeconds(1));
            Assert.Equal(1, notifier.Count);
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, (await LoadSingleAttemptAsync(repository)).State);
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Fact]
    public async Task ProductionService_CancellationDuringSendLeavesOutcomeUnknownWithoutAutomaticResend()
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now);
            var notifier = new BlockingNotifier();
            await using var service = new ReminderNotificationService(repository, notifier);
            using var cancellation = new CancellationTokenSource();

            var cancelledCheck = service.CheckDueRemindersAsync(now, cancellation.Token);
            await notifier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await cancelledCheck;

            var interrupted = await LoadSingleAttemptAsync(repository);
            Assert.Equal(ReminderDeliveryAttemptState.InFlight, interrupted.State);
            await service.CheckDueRemindersAsync(now.AddSeconds(5));
            var recovered = await LoadSingleAttemptAsync(repository);
            Assert.Equal(ReminderDeliveryAttemptState.OutcomeUnknown, recovered.State);
            Assert.Equal(1, notifier.Count);
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Fact]
    public async Task ProductionService_CancellationAfterInFlightPersistRestoresPendingAttemptBeforeDispatch()
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now);
            using var cancellation = new CancellationTokenSource();
            var cancellingRepository = new CancelAfterInFlightAttemptSaved(repository, cancellation);
            var notifier = new RecordingNotifier();
            await using var service = new ReminderNotificationService(cancellingRepository, notifier);

            await service.CheckDueRemindersAsync(now, cancellation.Token);

            Assert.True(cancellation.IsCancellationRequested);
            Assert.Equal(0, notifier.Count);
            Assert.Null(await repository.LoadSettingValueAsync("reminder:attempts"));
            await service.CheckDueRemindersAsync(now);
            Assert.Equal(1, notifier.Count);
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, (await LoadSingleAttemptAsync(repository)).State);
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Fact]
    public async Task ProductionService_NullLedgerFailsClosedBeforeNotifying()
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now);
            await repository.SaveSettingValueAsync("reminder:attempts", "null");
            var notifier = new RecordingNotifier();
            await using var service = new ReminderNotificationService(repository, notifier);

            await service.CheckDueRemindersAsync(now);

            Assert.Equal(0, notifier.Count);
            Assert.Contains("JSON null", service.CurrentDiagnostics.LastError);
            Assert.Equal("null", await repository.LoadSettingValueAsync("reminder:attempts"));
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Fact]
    public async Task ProductionService_InFlightLedgerWriteFailurePreventsExternalDelivery()
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now);
            var notifier = new RecordingNotifier();
            await using var service = new ReminderNotificationService(
                new FailAttemptLedgerWrite(repository), notifier);

            await service.CheckDueRemindersAsync(now);

            Assert.Equal(0, notifier.Count);
            Assert.Equal(ReminderDiagnosticText.ForException(new IOException()), service.CurrentDiagnostics.LastError);
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Fact]
    public async Task ProductionService_DeliveredLedgerWriteFailureRecoversAsUnknownWithoutAutomaticResend()
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now);
            var firstNotifier = new RecordingNotifier();
            var failingRepository = new FailDeliveredAttemptWrite(repository);
            string? firstServiceError;
            await using (var firstService = new ReminderNotificationService(
                failingRepository, firstNotifier))
            {
                await firstService.CheckDueRemindersAsync(now);
                firstServiceError = firstService.CurrentDiagnostics.LastError;
            }

            Assert.True(failingRepository.FailureTriggered);
            Assert.Equal(ReminderDiagnosticText.ForException(new IOException()), firstServiceError);
            Assert.Equal(1, firstNotifier.Count);
            var attemptAfterFailedCommit = await LoadSingleAttemptAsync(repository);
            Assert.Equal(ReminderDeliveryAttemptState.InFlight, attemptAfterFailedCommit.State);

            var restartedNotifier = new RecordingNotifier();
            await using (var restartedService = new ReminderNotificationService(repository, restartedNotifier))
            {
                await restartedService.CheckDueRemindersAsync(now.AddMinutes(1));
            }

            Assert.Equal(0, restartedNotifier.Count);
            var recoveredAttempt = await LoadSingleAttemptAsync(repository);
            Assert.Equal(ReminderDeliveryAttemptState.OutcomeUnknown, recoveredAttempt.State);
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Theory]
    [InlineData("reminder:fired")]
    [InlineData("reminder:snoozed")]
    [InlineData("reminder:history")]
    public async Task ProductionService_PostDeliveryStateWriteFailureDoesNotRedeliver(string settingKey)
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now);
            var firstNotifier = new RecordingNotifier();
            var failingRepository = new FailFirstSettingWrite(repository, settingKey);
            string? firstServiceError;
            await using (var firstService = new ReminderNotificationService(
                failingRepository, firstNotifier))
            {
                await firstService.CheckDueRemindersAsync(now);
                firstServiceError = firstService.CurrentDiagnostics.LastError;
            }

            Assert.True(failingRepository.FailureTriggered);
            Assert.Equal(ReminderDiagnosticText.ForException(new IOException()), firstServiceError);
            Assert.Equal(1, firstNotifier.Count);
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, (await LoadSingleAttemptAsync(repository)).State);

            var restartedNotifier = new RecordingNotifier();
            await using (var restartedService = new ReminderNotificationService(repository, restartedNotifier))
            {
                await restartedService.CheckDueRemindersAsync(now.AddMinutes(1));
            }

            Assert.Equal(0, restartedNotifier.Count);
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, (await LoadSingleAttemptAsync(repository)).State);
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Fact]
    public async Task ProductionService_ExplicitRetryAndSnoozeDoNotBypassDeliveryState()
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now.AddMinutes(30), reminderMinutesBeforeStart: 60);
            var notifier = new FailOnceNotifier();
            await using var service = new ReminderNotificationService(repository, notifier, new FixedTimeProvider(now));

            await service.CheckDueRemindersAsync(now);
            var attempt = await LoadSingleAttemptAsync(repository);
            Assert.Equal(ReminderDeliveryAttemptState.OutcomeUnknown, attempt.State);

            Assert.True(await service.RetryDeliveryAttemptAsync(attempt.OccurrenceKey));
            Assert.Equal(2, notifier.Count);
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, (await LoadSingleAttemptAsync(repository)).State);

            await service.SnoozeAsync(attempt.OccurrenceKey, 10, now);
            Assert.Equal(ReminderDeliveryAttemptState.RetryScheduled, (await LoadSingleAttemptAsync(repository)).State);
            await service.CheckDueRemindersAsync(now.AddMinutes(5));
            Assert.Equal(2, notifier.Count);
            await service.CheckDueRemindersAsync(now.AddMinutes(11));
            Assert.Equal(3, notifier.Count);
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, (await LoadSingleAttemptAsync(repository)).State);
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{invalid snooze JSON")]
    public async Task ProductionService_CorruptOrMissingSnoozeMapDoesNotRetryBeforePersistedDeadline(string? corruptSnoozeState)
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now.AddMinutes(30), reminderMinutesBeforeStart: 60);
            var notifier = new FailOnceNotifier();
            var occurrenceKey = string.Empty;
            await using (var service = new ReminderNotificationService(repository, notifier, new FixedTimeProvider(now)))
            {
                await service.CheckDueRemindersAsync(now);
                var failedAttempt = await LoadSingleAttemptAsync(repository);
                occurrenceKey = failedAttempt.OccurrenceKey;
                Assert.Equal(ReminderDeliveryAttemptState.OutcomeUnknown, failedAttempt.State);

                await service.SnoozeAsync(occurrenceKey, 10, now);
                Assert.Equal(ReminderDeliveryAttemptState.RetryScheduled, (await LoadSingleAttemptAsync(repository)).State);
            }

            await repository.SaveSettingValueAsync("reminder:snoozed", corruptSnoozeState);
            await using (var restartedService = new ReminderNotificationService(repository, notifier, new FixedTimeProvider(now)))
            {
                await restartedService.CheckDueRemindersAsync(now.AddMinutes(5));

                Assert.Equal(1, notifier.Count);
                var heldAttempt = await LoadSingleAttemptAsync(repository);
                Assert.Equal(ReminderDeliveryAttemptState.RetryScheduled, heldAttempt.State);
                Assert.Contains(restartedService.CurrentDiagnostics.Candidates,
                    candidate => candidate.OccurrenceKey == occurrenceKey && candidate.Reason == "スヌーズ中");

                await restartedService.CheckDueRemindersAsync(now.AddMinutes(11));
                Assert.Equal(2, notifier.Count);
                Assert.Equal(ReminderDeliveryAttemptState.Delivered, (await LoadSingleAttemptAsync(repository)).State);
            }
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Theory]
    [InlineData("todo")]
    [InlineData("multiple-reminders")]
    public async Task ProductionService_TodoAndMultipleReminderPathsHonorPersistedSnoozeDeadline(string eventKind)
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            var calendarEvent = eventKind switch
            {
                "todo" => new CalendarEvent
                {
                    Id = "snooze-todo",
                    CalendarId = "primary",
                    Title = "Synthetic todo",
                    Description = "#todoA0%",
                    IsTodoLike = true,
                    IsAllDay = true,
                    Start = now.Date,
                    End = now.Date.AddDays(1)
                },
                "multiple-reminders" => new CalendarEvent
                {
                    Id = "snooze-multiple",
                    CalendarId = "primary",
                    Title = "Synthetic multiple reminders",
                    Start = now.AddHours(1),
                    End = now.AddHours(2),
                    AppReminderMinutesBeforeStart = [60, 30],
                    IsAppReminderEnabled = true
                },
                _ => throw new ArgumentOutOfRangeException(nameof(eventKind))
            };
            await repository.SaveEventAsync(calendarEvent);

            var notifier = new FailOnceNotifier();
            string occurrenceKey;
            await using (var service = new ReminderNotificationService(repository, notifier, new FixedTimeProvider(now)))
            {
                await service.CheckDueRemindersAsync(now);
                occurrenceKey = (await LoadSingleAttemptAsync(repository)).OccurrenceKey;
                await service.SnoozeAsync(occurrenceKey, 10, now);
                await service.CheckDueRemindersAsync(now.AddMinutes(5));
                Assert.Equal(1, notifier.Count);
            }

            await repository.SaveSettingValueAsync("reminder:snoozed", "{corrupt");
            await using (var restartedService = new ReminderNotificationService(repository, notifier, new FixedTimeProvider(now)))
            {
                await restartedService.CheckDueRemindersAsync(now.AddMinutes(5));

                Assert.Equal(1, notifier.Count);
                Assert.Equal(ReminderDeliveryAttemptState.RetryScheduled, (await LoadSingleAttemptAsync(repository)).State);
                Assert.Contains(restartedService.CurrentDiagnostics.Candidates,
                    candidate => candidate.OccurrenceKey == occurrenceKey && candidate.Reason == "スヌーズ中");

                await restartedService.CheckDueRemindersAsync(now.AddMinutes(11));
                Assert.Equal(2, notifier.Count);
                Assert.Equal(ReminderDeliveryAttemptState.Delivered, (await LoadSingleAttemptAsync(repository)).State);
            }
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Fact]
    public async Task ProductionService_LegacyRetryScheduledAttemptWithoutDeadlineIsHeldForExplicitUserAction()
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now.AddMinutes(30), reminderMinutesBeforeStart: 60);
            var notifier = new FailOnceNotifier();
            var occurrenceKey = string.Empty;
            await using (var service = new ReminderNotificationService(repository, notifier, new FixedTimeProvider(now)))
            {
                await service.CheckDueRemindersAsync(now);
                occurrenceKey = (await LoadSingleAttemptAsync(repository)).OccurrenceKey;
                await service.SnoozeAsync(occurrenceKey, 10, now);
                await service.CheckDueRemindersAsync(now.AddMinutes(5));
                Assert.Equal(1, notifier.Count);
            }

            var attempts = JsonNode.Parse((await repository.LoadSettingValueAsync("reminder:attempts"))!)!.AsObject();
            attempts[occurrenceKey]!.AsObject().Remove(nameof(ReminderDeliveryAttempt.RetryScheduledUntil));
            await repository.SaveSettingValueAsync("reminder:attempts", attempts.ToJsonString());
            await repository.SaveSettingValueAsync("reminder:snoozed", "{corrupt");

            await using (var restartedService = new ReminderNotificationService(repository, notifier, new FixedTimeProvider(now)))
            {
                await restartedService.CheckDueRemindersAsync(now.AddMinutes(5));

                Assert.Equal(1, notifier.Count);
                var heldAttempt = await LoadSingleAttemptAsync(repository);
                Assert.Equal(ReminderDeliveryAttemptState.OutcomeUnknown, heldAttempt.State);
                Assert.True(heldAttempt.RequiresUserAction);
                Assert.Contains("自動再通知を保留", heldAttempt.LastError, StringComparison.Ordinal);
            }
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Theory]
    [InlineData("reminder:snoozed")]
    [InlineData("reminder:attempts")]
    [InlineData("reminder:history")]
    public async Task ProductionService_SnoozeWriteFailureRollsBackAllPersistentSnoozeState(string failedKey)
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now);
            await using var service = new ReminderNotificationService(repository, new RecordingNotifier());
            await service.CheckDueRemindersAsync(now);
            var occurrenceKey = (await LoadSingleAttemptAsync(repository)).OccurrenceKey;
            var historyBefore = await repository.LoadSettingValueAsync("reminder:history");
            await using (var connection = new SqliteConnection($"Data Source={repository.DatabasePath}"))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = $"CREATE TRIGGER reject_snooze_state BEFORE INSERT ON settings WHEN NEW.key = '{failedKey}' BEGIN SELECT RAISE(ABORT, 'synthetic snooze state failure'); END;";
                await command.ExecuteNonQueryAsync();
            }

            await Assert.ThrowsAsync<SqliteException>(() => service.SnoozeAsync(occurrenceKey, 10, now));

            Assert.Null(await repository.LoadSettingValueAsync("reminder:snoozed"));
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, (await LoadSingleAttemptAsync(repository)).State);
            Assert.Equal(historyBefore, await repository.LoadSettingValueAsync("reminder:history"));
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Fact]
    public async Task ProductionService_StopWaitsForInFlightNotifierAndFinalPersistence()
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now);
            var notifier = new BlockingNotifier();
            var service = new ReminderNotificationService(repository, notifier, new FixedTimeProvider(now));
            var check = service.CheckDueRemindersAsync(now);
            await notifier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var stop = service.StopAsync();
            Assert.False(stop.IsCompleted);
            notifier.Release.TrySetResult();
            var drainTimer = Stopwatch.StartNew();
            await Task.WhenAll(check, stop);
            drainTimer.Stop();

            Assert.Equal(1, notifier.Count);
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, (await LoadSingleAttemptAsync(repository)).State);
            _output.WriteLine($"stop_after_notifier_release_ms={drainTimer.Elapsed.TotalMilliseconds:F2}; in_flight=1; delivery_state=Delivered");
            await service.DisposeAsync();
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    [Fact]
    public async Task ProductionService_CancelledStopWaitDoesNotDisposeOrAbandonInFlightDelivery()
    {
        var (directory, repository) = await CreateRepositoryAsync();
        try
        {
            var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
            await SaveDueEventAsync(repository, now);
            var notifier = new BlockingNotifier();
            var service = new ReminderNotificationService(repository, notifier, new FixedTimeProvider(now));
            var check = service.CheckDueRemindersAsync(now);
            await notifier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.StopAsync(cancellation.Token));
            }

            Assert.False(check.IsCompleted);
            notifier.Release.TrySetResult();
            await check;
            Assert.Equal(ReminderDeliveryAttemptState.Delivered, (await LoadSingleAttemptAsync(repository)).State);
            await service.StopAsync();
            await service.DisposeAsync();
        }
        finally { await DisposeRepositoryAsync(directory); }
    }

    private static async Task<(string Directory, CalendarRepository Repository)> CreateRepositoryAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"production-reminder-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var repository = new CalendarRepository(Path.Combine(directory, "calendar.db"));
        await repository.InitializeAsync();
        return (directory, repository);
    }

    private static Task SaveDueEventAsync(CalendarRepository repository, DateTimeOffset now, int reminderMinutesBeforeStart = 0) => repository.SaveEventAsync(new CalendarEvent
    {
        Id = "cloud-due-event", CalendarId = "primary", Title = "Synthetic reminder",
        Start = now, End = now.AddHours(1), ReminderMinutesBeforeStart = reminderMinutesBeforeStart,
        AppReminderMinutesBeforeStart = [reminderMinutesBeforeStart], IsAppReminderEnabled = true
    });

    private static async Task<ReminderDeliveryAttempt> LoadSingleAttemptAsync(CalendarRepository repository)
    {
        var attempts = JsonSerializer.Deserialize<Dictionary<string, ReminderDeliveryAttempt>>(
            (await repository.LoadSettingValueAsync("reminder:attempts"))!);
        return Assert.Single(attempts!).Value;
    }

    private static Task DisposeRepositoryAsync(string directory)
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(directory, recursive: true);
        return Task.CompletedTask;
    }

    private sealed class RecordingNotifier : IReminderNotifier
    {
        public int Count { get; private set; }
        public Task ShowAsync(ReminderNotification notification, CancellationToken cancellationToken = default)
        {
            Count++;
            return Task.CompletedTask;
        }
    }

    private sealed class FailOnceNotifier : IReminderNotifier
    {
        public int Count { get; private set; }
        public Task ShowAsync(ReminderNotification notification, CancellationToken cancellationToken = default)
        {
            Count++;
            return Count == 1 ? Task.FromException(new IOException("synthetic first delivery failure")) : Task.CompletedTask;
        }
    }

    private sealed class BlockingNotifier : IReminderNotifier
    {
        public int Count { get; private set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task ShowAsync(ReminderNotification notification, CancellationToken cancellationToken = default)
        {
            Count++;
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class CancelAfterEventsLoaded(IReminderRepository inner, CancellationTokenSource cancellation) : IReminderRepository
    {
        public CancellationToken ObservedToken { get; private set; }
        public async Task<IReadOnlyList<CalendarEvent>> LoadEventsAsync(DateTimeOffset start, DateTimeOffset end,
            bool includeDeleted = false, CancellationToken cancellationToken = default,
            IReadOnlyCollection<string>? calendarIds = null)
        {
            ObservedToken = cancellationToken;
            var events = await inner.LoadEventsAsync(start, end, includeDeleted, cancellationToken, calendarIds);
            cancellation.Cancel();
            return events;
        }
        public Task<CalendarEvent?> FindEventByIdAsync(string? id) => inner.FindEventByIdAsync(id);
        public Task<string?> LoadSettingValueAsync(string key) => inner.LoadSettingValueAsync(key);
        public Task SaveSettingValueAsync(string key, string? value) => inner.SaveSettingValueAsync(key, value);
        public Task SaveSettingValuesAsync(IReadOnlyDictionary<string, string?> values) => inner.SaveSettingValuesAsync(values);
    }

    private sealed class CancelAfterInFlightAttemptSaved(IReminderRepository inner, CancellationTokenSource cancellation) : IReminderRepository
    {
        private int _cancelled;
        public Task<IReadOnlyList<CalendarEvent>> LoadEventsAsync(DateTimeOffset start, DateTimeOffset end,
            bool includeDeleted = false, CancellationToken cancellationToken = default,
            IReadOnlyCollection<string>? calendarIds = null) =>
            inner.LoadEventsAsync(start, end, includeDeleted, cancellationToken, calendarIds);
        public Task<CalendarEvent?> FindEventByIdAsync(string? id) => inner.FindEventByIdAsync(id);
        public Task<string?> LoadSettingValueAsync(string key) => inner.LoadSettingValueAsync(key);
        public Task SaveSettingValuesAsync(IReadOnlyDictionary<string, string?> values) => inner.SaveSettingValuesAsync(values);
        public async Task SaveSettingValueAsync(string key, string? value)
        {
            await inner.SaveSettingValueAsync(key, value);
            if (key == "reminder:attempts" && value is not null && Volatile.Read(ref _cancelled) == 0
                && JsonSerializer.Deserialize<Dictionary<string, ReminderDeliveryAttempt>>(value)?.Values
                    .Any(attempt => attempt.State == ReminderDeliveryAttemptState.InFlight) == true
                && Interlocked.Exchange(ref _cancelled, 1) == 0)
            {
                cancellation.Cancel();
            }
        }
    }

    private sealed class FailAttemptLedgerWrite(IReminderRepository inner) : IReminderRepository
    {
        public Task<IReadOnlyList<CalendarEvent>> LoadEventsAsync(DateTimeOffset start, DateTimeOffset end,
            bool includeDeleted = false, CancellationToken cancellationToken = default,
            IReadOnlyCollection<string>? calendarIds = null) =>
            inner.LoadEventsAsync(start, end, includeDeleted, cancellationToken, calendarIds);
        public Task<CalendarEvent?> FindEventByIdAsync(string? id) => inner.FindEventByIdAsync(id);
        public Task<string?> LoadSettingValueAsync(string key) => inner.LoadSettingValueAsync(key);
        public Task SaveSettingValueAsync(string key, string? value) => key == "reminder:attempts"
            ? Task.FromException(new IOException("synthetic ledger write failure"))
            : inner.SaveSettingValueAsync(key, value);
        public Task SaveSettingValuesAsync(IReadOnlyDictionary<string, string?> values) => inner.SaveSettingValuesAsync(values);
    }

    private sealed class FailDeliveredAttemptWrite(IReminderRepository inner) : IReminderRepository
    {
        private int _failed;
        public bool FailureTriggered => Volatile.Read(ref _failed) == 1;
        public Task<IReadOnlyList<CalendarEvent>> LoadEventsAsync(DateTimeOffset start, DateTimeOffset end,
            bool includeDeleted = false, CancellationToken cancellationToken = default,
            IReadOnlyCollection<string>? calendarIds = null) =>
            inner.LoadEventsAsync(start, end, includeDeleted, cancellationToken, calendarIds);
        public Task<CalendarEvent?> FindEventByIdAsync(string? id) => inner.FindEventByIdAsync(id);
        public Task<string?> LoadSettingValueAsync(string key) => inner.LoadSettingValueAsync(key);
        public Task SaveSettingValuesAsync(IReadOnlyDictionary<string, string?> values) => inner.SaveSettingValuesAsync(values);
        public Task SaveSettingValueAsync(string key, string? value)
        {
            if (key == "reminder:attempts" && value is not null
                && Interlocked.CompareExchange(ref _failed, 1, 0) == 0)
            {
                var attempts = JsonSerializer.Deserialize<Dictionary<string, ReminderDeliveryAttempt>>(value);
                if (attempts?.Values.Any(attempt => attempt.State == ReminderDeliveryAttemptState.Delivered) == true)
                {
                    Volatile.Write(ref _failed, 1);
                    return Task.FromException(new IOException("synthetic Delivered ledger commit failure"));
                }
                Volatile.Write(ref _failed, 0);
            }
            return inner.SaveSettingValueAsync(key, value);
        }
    }

    private sealed class FailFirstSettingWrite(IReminderRepository inner, string failedKey) : IReminderRepository
    {
        private int _failed;
        public bool FailureTriggered => Volatile.Read(ref _failed) == 1;
        public Task<IReadOnlyList<CalendarEvent>> LoadEventsAsync(DateTimeOffset start, DateTimeOffset end,
            bool includeDeleted = false, CancellationToken cancellationToken = default,
            IReadOnlyCollection<string>? calendarIds = null) =>
            inner.LoadEventsAsync(start, end, includeDeleted, cancellationToken, calendarIds);
        public Task<CalendarEvent?> FindEventByIdAsync(string? id) => inner.FindEventByIdAsync(id);
        public Task<string?> LoadSettingValueAsync(string key) => inner.LoadSettingValueAsync(key);
        public Task SaveSettingValuesAsync(IReadOnlyDictionary<string, string?> values) => inner.SaveSettingValuesAsync(values);
        public Task SaveSettingValueAsync(string key, string? value)
        {
            if (key == failedKey && Interlocked.CompareExchange(ref _failed, 1, 0) == 0)
                return Task.FromException(new IOException($"synthetic {failedKey} write failure"));
            return inner.SaveSettingValueAsync(key, value);
        }
    }
}
