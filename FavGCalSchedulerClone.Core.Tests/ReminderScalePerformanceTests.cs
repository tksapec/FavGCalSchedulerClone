using System.Diagnostics;
using System.Text.Json;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class ReminderScalePerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public async Task CancellationDuringRecurrenceExpansionDoesNotDispatchOrPersistAttempts()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"reminder-expansion-cancel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var repository = new CalendarRepository(Path.Combine(directory, "calendar.db"));
        try
        {
            await repository.InitializeAsync();
            var start = new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);
            var events = Enumerable.Range(0, 15_000).Select(index => new CalendarEvent
            {
                Id = $"cancel-series-{index:D5}",
                CalendarId = "primary",
                Title = "Synthetic recurrence",
                Start = start,
                End = start.AddMinutes(5),
                RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=32\"]"
            }).ToArray();
            var repositoryWithSyntheticSeries = new SyntheticEventListRepository(repository, events);
            var notifier = new CountingNotifier();
            await using var service = new ReminderNotificationService(repositoryWithSyntheticSeries, notifier);
            using var cancellation = new CancellationTokenSource();
            using var allowExpansionToContinue = new ManualResetEventSlim();
            var firstOccurrenceExpanded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pausedAtFirstOccurrence = 0;
            service.OnRecurrenceOccurrenceExpanded = () =>
            {
                if (Interlocked.Exchange(ref pausedAtFirstOccurrence, 1) == 0)
                {
                    firstOccurrenceExpanded.TrySetResult();
                    if (!allowExpansionToContinue.Wait(TimeSpan.FromSeconds(5)))
                    {
                        throw new TimeoutException("The test did not release the recurrence expansion barrier.");
                    }
                }
            };

            var check = Task.Run(() => service.CheckDueRemindersAsync(start, cancellation.Token));
            await repositoryWithSyntheticSeries.EventsReturned.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                await firstOccurrenceExpanded.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(check.IsCompleted, "The first synthetic recurrence occurrence must be held inside expansion.");
                cancellation.Cancel();
            }
            finally
            {
                allowExpansionToContinue.Set();
            }
            await check.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(0, notifier.Count);
            Assert.Null(await repository.LoadSettingValueAsync("reminder:attempts"));
            output.WriteLine("Cancellation was requested after synthetic recurring masters were loaded and while expansion remained active; no attempts or external notifications were created.");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DuplicateOccurrenceKeysRemainBlockedAndDiagnosticKeepsFirstCandidate()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"reminder-duplicate-key-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var repository = new CalendarRepository(Path.Combine(directory, "calendar.db"));
        try
        {
            await repository.InitializeAsync();
            var now = new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);
            var eventStart = now.AddMinutes(10);
            var duplicate = new CalendarEvent
            {
                Id = "duplicate-occurrence",
                CalendarId = "primary",
                Title = "First source candidate",
                Start = eventStart,
                End = eventStart.AddHours(1),
                ReminderMinutesBeforeStart = 10,
                AppReminderMinutesBeforeStart = [10],
                IsAppReminderEnabled = true
            };
            var attempt = new ReminderDeliveryAttempt(
                $"{duplicate.Id}:{duplicate.Start.UtcTicks}:10", duplicate.Id, duplicate.Id, duplicate.UpdatedAt.UtcTicks,
                duplicate.Title, duplicate.DateDisplayText, now, duplicate.Start, duplicate.Start, 10, duplicate.CalendarId,
                false, ReminderDeliveryAttemptState.OutcomeUnknown, 1, now, "synthetic review hold");
            await repository.SaveSettingValueAsync("reminder:attempts", JsonSerializer.Serialize(
                new Dictionary<string, ReminderDeliveryAttempt> { [attempt.OccurrenceKey] = attempt }));
            var withDuplicateSource = new SyntheticEventListRepository(repository, [duplicate, duplicate]);
            var notifier = new CountingNotifier();
            await using var service = new ReminderNotificationService(withDuplicateSource, notifier);

            await service.CheckDueRemindersAsync(now);

            Assert.Equal(2, service.CurrentDiagnostics.CandidateCount);
            Assert.Equal(0, service.CurrentDiagnostics.DueCount);
            Assert.Equal("First source candidate", service.CurrentDiagnostics.Candidates[0].Title);
            Assert.Equal("結果不明・自動再送保留", service.CurrentDiagnostics.Candidates[0].Reason);
            // Match the existing first-match diagnostic update for duplicate occurrence keys.
            Assert.Equal("通知対象", service.CurrentDiagnostics.Candidates[1].Reason);
            Assert.Equal(0, notifier.Count);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task UnknownAttemptsForLargeDueBatch_ReportsLatencyAndPreservesEveryHold()
    {
        const int eventCount = 3_000;
        var directory = Path.Combine(Path.GetTempPath(), $"reminder-scale-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var repository = new CalendarRepository(Path.Combine(directory, "calendar.db"));
        var now = new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);
        try
        {
            await repository.InitializeAsync();
            var events = Enumerable.Range(0, eventCount).Select(index =>
            {
                var start = now.AddMinutes(10);
                return new CalendarEvent
                {
                    Id = $"reminder-scale-{index:D5}",
                    CalendarId = "primary",
                    Title = "Synthetic scale reminder",
                    Start = start,
                    End = start.AddHours(1),
                    ReminderMinutesBeforeStart = 10,
                    AppReminderMinutesBeforeStart = [10],
                    IsAppReminderEnabled = true
                };
            }).ToArray();
            await CalendarRepositoryAtomicWriter.SaveEventsAsync(repository, events);
            var attempts = events.ToDictionary(
                item => $"{item.Id}:{item.Start.UtcTicks}:10",
                item => new ReminderDeliveryAttempt(
                    $"{item.Id}:{item.Start.UtcTicks}:10", item.Id, item.Id, item.UpdatedAt.UtcTicks,
                    item.Title, item.DateDisplayText, now, item.Start, item.Start, 10, item.CalendarId, false,
                    ReminderDeliveryAttemptState.OutcomeUnknown, 1, now, null),
                StringComparer.Ordinal);
            await repository.SaveSettingValueAsync("reminder:attempts", JsonSerializer.Serialize(attempts));

            await using var service = new ReminderNotificationService(repository, new NullNotifier());
            for (var i = 0; i < 2; i++) await service.CheckDueRemindersAsync(now);

            var samples = new List<double>();
            for (var i = 0; i < 5; i++)
            {
                var timer = Stopwatch.StartNew();
                await service.CheckDueRemindersAsync(now);
                timer.Stop();
                samples.Add(timer.Elapsed.TotalMilliseconds);
            }

            samples.Sort();
            Assert.Equal(eventCount, service.CurrentDiagnostics.CandidateCount);
            Assert.Equal(0, service.CurrentDiagnostics.DueCount);
            Assert.Equal(eventCount, service.CurrentDiagnostics.Candidates.Count);
            Assert.All(service.CurrentDiagnostics.Candidates,
                candidate => Assert.Equal("結果不明・自動再送保留", candidate.Reason));
            Assert.Equal(eventCount, service.CurrentDiagnostics.PendingDeliveryAttempts.Count);
            output.WriteLine($"due_source_rows={eventCount}; blocked_attempts={eventCount}; warmups=2; samples=5; elapsed_ms_min_median_max={samples[0]:F2}/{samples[2]:F2}/{samples[4]:F2}");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class NullNotifier : IReminderNotifier
    {
        public Task ShowAsync(ReminderNotification notification, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("All synthetic notifications must remain blocked by their ledger.");
    }

    private sealed class CountingNotifier : IReminderNotifier
    {
        public int Count { get; private set; }
        public Task ShowAsync(ReminderNotification notification, CancellationToken cancellationToken = default)
        {
            Count++;
            return Task.CompletedTask;
        }
    }

    private sealed class SyntheticEventListRepository(IReminderRepository inner, IReadOnlyList<CalendarEvent> events) : IReminderRepository
    {
        public TaskCompletionSource EventsReturned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<CalendarEvent>> LoadEventsAsync(DateTimeOffset start, DateTimeOffset end,
            bool includeDeleted = false, CancellationToken cancellationToken = default,
            IReadOnlyCollection<string>? calendarIds = null)
        {
            EventsReturned.TrySetResult();
            return Task.FromResult(events);
        }
        public Task<CalendarEvent?> FindEventByIdAsync(string? id) => inner.FindEventByIdAsync(id);
        public Task<string?> LoadSettingValueAsync(string key) => inner.LoadSettingValueAsync(key);
        public Task SaveSettingValueAsync(string key, string? value) => inner.SaveSettingValueAsync(key, value);
        public Task SaveSettingValuesAsync(IReadOnlyDictionary<string, string?> values) => inner.SaveSettingValuesAsync(values);
    }
}
