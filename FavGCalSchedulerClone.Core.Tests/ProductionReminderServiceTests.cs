using System.Text.Json;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class ProductionReminderServiceTests
{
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
            Assert.Contains("synthetic ledger write failure", service.CurrentDiagnostics.LastError);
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

    private static Task SaveDueEventAsync(CalendarRepository repository, DateTimeOffset now) => repository.SaveEventAsync(new CalendarEvent
    {
        Id = "cloud-due-event", CalendarId = "primary", Title = "Synthetic reminder",
        Start = now, End = now.AddHours(1), ReminderMinutesBeforeStart = 0,
        AppReminderMinutesBeforeStart = [0], IsAppReminderEnabled = true
    });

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
    }
}
