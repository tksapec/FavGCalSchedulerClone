using FavGCalSchedulerClone.App.Models;
using Microsoft.Data.Sqlite;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;

namespace FavGCalSchedulerClone.Tests;

public sealed class ReminderNotificationServiceTests : IDisposable
{
    private readonly TestTempDirectory _tempFiles = new("renewal-reminder");

    public void Dispose() => _tempFiles.Dispose();
    [Fact]
    public async Task TodoReminder_UsesFixed0815OnceAndIgnoresLegacyReminderFields()
    {
        var repository = await CreateRepositoryAsync();
        var notifier = new RecordingNotifier();
        using var service = new ReminderNotificationService(repository, notifier);
        var dueDate = DateTime.Today.AddDays(2);
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "fixed-todo", Title = "Todo", Description = "#todoA0%", IsTodoLike = true,
            IsAllDay = true, Start = new DateTimeOffset(dueDate), End = new DateTimeOffset(dueDate.AddDays(1)),
            ReminderMinutesBeforeStart = 0, AppReminderMinutesBeforeStart = [0, 30, 45],
            GoogleEmailReminderMinutesBeforeStart = [0, 30], IsAppReminderEnabled = true,
            IsGoogleEmailReminderEnabled = true
        });
        var remindAt = TodoReminderPolicy.GetReminderTime(dueDate);

        await service.CheckDueRemindersAsync(remindAt.AddSeconds(-1));
        Assert.Equal(0, notifier.Count);
        await service.CheckDueRemindersAsync(remindAt);
        await service.CheckDueRemindersAsync(remindAt.AddSeconds(30));
        await service.CheckDueRemindersAsync(remindAt.AddMinutes(45));

        Assert.Equal(1, notifier.Count);
        Assert.Contains(TodoReminderPolicy.OccurrenceKeySuffix,
            (await service.LoadDiagnosticsAsync()).Candidates.Single().OccurrenceKey);
    }

    [Fact]
    public async Task TodoReminder_NotifiesLateOnDueDateButNotAfterDueDate()
    {
        var repository = await CreateRepositoryAsync();
        var notifier = new RecordingNotifier();
        using var service = new ReminderNotificationService(repository, notifier);
        var dueDate = DateTime.Today.AddDays(2);
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "late-todo", Title = "Late Todo", Description = "#todoA0%", IsTodoLike = true,
            IsAllDay = true, Start = new DateTimeOffset(dueDate), End = new DateTimeOffset(dueDate.AddDays(1))
        });

        await service.CheckDueRemindersAsync(TodoReminderPolicy.GetReminderTime(dueDate).AddHours(4));
        await service.CheckDueRemindersAsync(TodoReminderPolicy.GetDueDayEnd(dueDate).AddSeconds(1));

        Assert.Equal(1, notifier.Count);
    }

    [Fact]
    public async Task TodoReminder_DoesNotNotifyCompletedTodo()
    {
        var repository = await CreateRepositoryAsync();
        var notifier = new RecordingNotifier();
        using var service = new ReminderNotificationService(repository, notifier);
        var dueDate = DateTime.Today.AddDays(2);
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "done-todo", Title = "Done", Description = "#todoA100%", IsTodoLike = true,
            IsAllDay = true, Start = new DateTimeOffset(dueDate), End = new DateTimeOffset(dueDate.AddDays(1))
        });

        await service.CheckDueRemindersDetailedAsync(TodoReminderPolicy.GetReminderTime(dueDate));

        Assert.Equal(0, notifier.Count);
        Assert.Contains(service.CurrentDiagnostics.Candidates, item => item.Reason == "完了ToDo");
    }

    [Fact]
    public async Task StartAsync_IsIdempotentAndPublishesMonitoringState()
    {
        var repository = await CreateRepositoryAsync();
        using var service = new ReminderNotificationService(repository, new RecordingNotifier());

        await service.StartAsync();
        await service.StartAsync();

        var diagnostics = await service.LoadDiagnosticsAsync();
        Assert.True(service.IsRunning);
        Assert.True(diagnostics.IsRunning);
        Assert.NotNull(diagnostics.LastCheckAt);
        Assert.NotNull(diagnostics.NextCheckAt);

        service.Stop();
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_OmitsNoReminderRowsButKeepsTheirCount()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository, new RecordingNotifier());
        var now = new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Future reminder",
            Start = now.AddHours(1),
            End = now.AddHours(2),
            ReminderMinutesBeforeStart = 10
        });
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "No reminder",
            Start = now.AddHours(2),
            End = now.AddHours(3)
        });

        await service.CheckDueRemindersAsync(now);
        var diagnostics = await service.LoadDiagnosticsAsync();

        Assert.Equal(2, diagnostics.StoredEventsCount);
        Assert.Equal(1, diagnostics.ReminderConfiguredCount);
        Assert.Equal(1, diagnostics.NoReminderCount);
        Assert.Equal(2, diagnostics.CandidateCount);
        Assert.Equal(0, diagnostics.DueCount);
        Assert.Contains(diagnostics.Candidates, item => item.Title == "Future reminder" && item.Reason == "通知時刻未到達");
        Assert.DoesNotContain(diagnostics.Candidates, item => item.Title == "No reminder");
    }

    [Fact]
    public async Task CheckDueRemindersDetailedAsync_IncludesAllCandidateReasons()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository, new RecordingNotifier());
        var now = new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Future reminder",
            Start = now.AddHours(1),
            End = now.AddHours(2),
            ReminderMinutesBeforeStart = 10
        });
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "No reminder",
            Start = now.AddHours(2),
            End = now.AddHours(3)
        });

        await service.CheckDueRemindersDetailedAsync(now);
        var diagnostics = await service.LoadDiagnosticsAsync();

        Assert.Equal(2, diagnostics.CandidateCount);
        Assert.Equal(2, diagnostics.Candidates.Count);
        Assert.Contains(diagnostics.Candidates, item => item.Title == "Future reminder" && item.Reason == "通知時刻未到達");
        Assert.Contains(diagnostics.Candidates, item => item.Title == "No reminder" && item.Reason == "アプリ内通知なし");
    }

    [Fact]
    public async Task CheckDueRemindersAsync_PersistsUnchangedDiagnosticsAtMostEveryFiveMinutes()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository, new RecordingNotifier());
        var now = new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Future reminder",
            Start = now.AddHours(1),
            End = now.AddHours(2),
            ReminderMinutesBeforeStart = 10
        });

        await service.CheckDueRemindersAsync(now);
        var firstJson = await repository.LoadSettingValueAsync("reminder:diagnostics");
        await service.CheckDueRemindersAsync(now.AddSeconds(30));
        var throttledJson = await repository.LoadSettingValueAsync("reminder:diagnostics");
        await service.CheckDueRemindersAsync(now.AddMinutes(5));
        var intervalJson = await repository.LoadSettingValueAsync("reminder:diagnostics");

        Assert.NotNull(firstJson);
        Assert.Equal(firstJson, throttledJson);
        Assert.NotEqual(firstJson, intervalJson);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_PersistsMeaningfulChangesImmediately()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository, new RecordingNotifier());
        var now = new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Future reminder",
            Start = now.AddHours(1),
            End = now.AddHours(2),
            ReminderMinutesBeforeStart = 10
        });
        await service.CheckDueRemindersAsync(now);
        var firstJson = await repository.LoadSettingValueAsync("reminder:diagnostics");
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "No reminder",
            Start = now.AddHours(2),
            End = now.AddHours(3)
        });

        await service.CheckDueRemindersAsync(now.AddSeconds(30));
        var changedJson = await repository.LoadSettingValueAsync("reminder:diagnostics");

        Assert.NotEqual(firstJson, changedJson);
        Assert.Equal(1, service.CurrentDiagnostics.NoReminderCount);
    }

    [Fact]
    public async Task CheckDueRemindersDetailedAsync_PersistsFullCandidatesImmediately()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository, new RecordingNotifier());
        var now = new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "No reminder",
            Start = now.AddHours(1),
            End = now.AddHours(2)
        });
        await service.CheckDueRemindersAsync(now);
        var regularJson = await repository.LoadSettingValueAsync("reminder:diagnostics");

        await service.CheckDueRemindersDetailedAsync(now.AddSeconds(30));
        var detailedJson = await repository.LoadSettingValueAsync("reminder:diagnostics");

        Assert.NotEqual(regularJson, detailedJson);
        Assert.Contains(service.CurrentDiagnostics.Candidates, item => item.Title == "No reminder" && item.Reason == "アプリ内通知なし");
    }

    [Fact]
    public async Task CheckDueRemindersAsync_IncludesGoogleEmailOnlyReminderDiagnostics()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository, new RecordingNotifier());
        var now = new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Google email reminder",
            Start = now.AddHours(1),
            End = now.AddHours(2),
            GoogleReminderMetadata = new GoogleReminderMetadata
            {
                UseDefault = false,
                EmailMinutes = [30],
                Source = "explicit"
            }
        });

        await service.CheckDueRemindersAsync(now);
        var diagnostic = Assert.Single(service.CurrentDiagnostics.Candidates);

        Assert.Equal("Google email reminder", diagnostic.Title);
        Assert.Equal("Googleメール通知のみ（本ツールのポップアップ通知対象外）", diagnostic.Reason);
        Assert.Equal("30分前", diagnostic.GoogleEmailReminderText);
        Assert.Equal("アプリ内通知: なし / Googleメール通知: 30分前", diagnostic.ReminderDifferenceText);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_ShowsAdoptedGoogleEmailReminderAsUserFacingText()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository, new RecordingNotifier());
        var now = new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Google email adopted reminder",
            Start = now.AddMinutes(30),
            End = now.AddHours(1),
            ReminderMinutesBeforeStart = 30,
            GoogleReminderMetadata = new GoogleReminderMetadata
            {
                UseDefault = false,
                EmailMinutes = [30],
                AdoptedReminderMinutes = 30,
                AdoptedReminderMethod = "email",
                Source = "explicit"
            }
        });

        await service.CheckDueRemindersAsync(now);
        var diagnostic = Assert.Single(service.CurrentDiagnostics.Candidates);

        Assert.Equal("Google email adopted reminder", diagnostic.Title);
        Assert.Equal("30分前", diagnostic.GoogleEmailReminderText);
        Assert.Equal("アプリ内通知: 30分前 / Googleメール通知: 30分前", diagnostic.ReminderDifferenceText);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_DoesNotNotifyWhenAppReminderDisabledAndGoogleEmailEnabled()
    {
        var repository = await CreateRepositoryAsync();
        var notifier = new RecordingNotifier();
        var service = new ReminderNotificationService(repository, notifier);
        var now = new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Google email only",
            Start = now.AddMinutes(30),
            End = now.AddHours(1),
            ReminderMinutesBeforeStart = 30,
            IsAppReminderEnabled = false,
            IsGoogleEmailReminderEnabled = true,
            GoogleReminderMetadata = new GoogleReminderMetadata
            {
                EmailMinutes = [30],
                AdoptedReminderMinutes = 30,
                AdoptedReminderMethod = "email"
            }
        });

        await service.CheckDueRemindersAsync(now);

        Assert.Equal(0, notifier.Count);
        var diagnostic = Assert.Single(service.CurrentDiagnostics.Candidates);
        Assert.Equal("Google email only", diagnostic.Title);
        Assert.Contains("アプリ内通知: なし", diagnostic.ReminderDifferenceText);
        Assert.Contains("Googleメール通知: 30分前", diagnostic.ReminderDifferenceText);
    }

    [Fact]
    public async Task ApplicationStartupService_StartsReminderMonitoringWithoutToastInitialization()
    {
        var repository = await CreateRepositoryAsync();
        var reminderService = new ReminderNotificationService(repository);
        var viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository));
        using var startup = new ApplicationStartupService(viewModel, reminderService);
        var notifier = new RecordingNotifier();

        await startup.InitializeAsync(null!, () => notifier);

        Assert.True(reminderService.IsRunning);
        Assert.Equal("通知監視を開始しました", viewModel.Status);
        await startup.StopAsync();
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Fact]
    public async Task CheckDueRemindersAsync_TriggersForTimedEvent()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var notifications = new List<ReminderNotification>();
        service.ReminderTriggered += notification =>
        {
            notifications.Add(notification);
            return Task.CompletedTask;
        };

        var start = new DateTimeOffset(2026, 5, 17, 10, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Design review",
            CalendarId = "primary",
            Start = start,
            End = start.AddHours(1),
            ReminderMinutesBeforeStart = 10
        });

        await service.CheckDueRemindersAsync(start.AddMinutes(-10));

        var notification = Assert.Single(notifications);
        Assert.Equal("Design review", notification.Title);
        Assert.Equal(start.AddMinutes(-10), notification.RemindAt);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_TriggersEachAppReminderMinuteSeparately()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var notifications = new List<ReminderNotification>();
        service.ReminderTriggered += notification =>
        {
            notifications.Add(notification);
            return Task.CompletedTask;
        };

        var start = new DateTimeOffset(2026, 5, 17, 10, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Multi reminder",
            CalendarId = "primary",
            Start = start,
            End = start.AddHours(1),
            AppReminderMinutesBeforeStart = [30, 10],
            GoogleEmailReminderMinutesBeforeStart = [60]
        });

        await service.CheckDueRemindersAsync(start.AddMinutes(-30));
        await service.CheckDueRemindersAsync(start.AddMinutes(-10));

        Assert.Equal([start.AddMinutes(-30), start.AddMinutes(-10)], notifications.Select(item => item.RemindAt).ToArray());
        Assert.All(notifications, item => Assert.Contains("Multi reminder", item.Title));
    }

    [Fact]
    public async Task CheckDueRemindersAsync_DoesNotTriggerForTimedEventAfterStart()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var notifications = new List<ReminderNotification>();
        service.ReminderTriggered += notification =>
        {
            notifications.Add(notification);
            return Task.CompletedTask;
        };

        var start = new DateTimeOffset(2026, 5, 17, 10, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Past timed event",
            CalendarId = "primary",
            Start = start,
            End = start.AddHours(1),
            ReminderMinutesBeforeStart = 10
        });

        await service.CheckDueRemindersAsync(start.AddMinutes(1));

        Assert.Empty(notifications);
        Assert.Contains(service.CurrentDiagnostics.Candidates, item =>
            item.Title == "Past timed event"
            && item.IsDue
            && item.Reason == "開始済みの予定");
    }

    [Fact]
    public async Task CheckDueRemindersAsync_TriggersDelayedReminderBeforeTimedEventStart()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var notifications = new List<ReminderNotification>();
        service.ReminderTriggered += notification =>
        {
            notifications.Add(notification);
            return Task.CompletedTask;
        };

        var start = new DateTimeOffset(2026, 5, 17, 10, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Delayed before start",
            CalendarId = "primary",
            Start = start,
            End = start.AddHours(1),
            ReminderMinutesBeforeStart = 10
        });

        await service.CheckDueRemindersAsync(start.AddMinutes(-1));

        Assert.Single(notifications);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_DoesNotRepeatSameOccurrence()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var count = 0;
        service.ReminderTriggered += _ =>
        {
            count++;
            return Task.CompletedTask;
        };

        var start = new DateTimeOffset(2026, 5, 17, 14, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Standup",
            CalendarId = "primary",
            Start = start,
            End = start.AddMinutes(30),
            ReminderMinutesBeforeStart = 5
        });

        var now = start.AddMinutes(-5);
        await service.CheckDueRemindersAsync(now);
        await service.CheckDueRemindersAsync(now.AddMinutes(1));

        Assert.Equal(1, count);
        var diagnostics = await service.LoadDiagnosticsAsync();
        Assert.Equal(1, diagnostics.FiredExcludedCount);
        Assert.Contains(diagnostics.Candidates, item => item.Title == "Standup" && item.Reason == "既に発火済み");
    }

    [Fact]
    public async Task CheckDueRemindersAsync_RespectsSnoozeUntilDue()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var notifications = new List<ReminderNotification>();
        service.ReminderTriggered += notification =>
        {
            notifications.Add(notification);
            return Task.CompletedTask;
        };

        var start = new DateTimeOffset(2026, 5, 17, 15, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Snoozed event",
            CalendarId = "primary",
            Start = start,
            End = start.AddMinutes(30),
            ReminderMinutesBeforeStart = 5
        });

        var dueAt = start.AddMinutes(-5);
        await service.CheckDueRemindersAsync(dueAt);
        var first = Assert.Single(notifications);
        await service.SnoozeAsync(first.OccurrenceKey, 5, dueAt);
        notifications.Clear();

        await service.CheckDueRemindersAsync(dueAt.AddMinutes(4));
        Assert.Empty(notifications);
        var snoozedDiagnostics = await service.LoadDiagnosticsAsync();
        Assert.Equal(1, snoozedDiagnostics.SnoozedExcludedCount);
        Assert.Contains(snoozedDiagnostics.Candidates, item => item.Reason == "スヌーズ中");

        await service.CheckDueRemindersAsync(dueAt.AddMinutes(5));
        Assert.Single(notifications);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_KeepsMostRecentFiftyHistoryItems()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var start = new DateTimeOffset(2026, 5, 17, 16, 0, 0, TimeSpan.FromHours(9));

        for (var index = 0; index < 55; index++)
        {
            await repository.SaveEventAsync(new CalendarEvent
            {
                Id = $"event-{index}",
                Title = $"Event {index}",
                CalendarId = "primary",
                Start = start,
                End = start.AddMinutes(30),
                ReminderMinutesBeforeStart = 0
            });
        }

        await service.CheckDueRemindersAsync(start);

        var history = await service.LoadHistoryAsync();
        Assert.Equal(50, history.Count);
        Assert.DoesNotContain(history, item => item.EventId == "event-0");
    }

    [Fact]
    public async Task CheckDueRemindersAsync_UsesMorningReminderForAllDayEvent()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var notifications = new List<ReminderNotification>();
        service.ReminderTriggered += notification =>
        {
            notifications.Add(notification);
            return Task.CompletedTask;
        };

        var day = new DateTime(2026, 5, 17);
        var offset = TimeZoneInfo.Local.GetUtcOffset(day);
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Holiday",
            CalendarId = "primary",
            Start = new DateTimeOffset(day, offset),
            End = new DateTimeOffset(day.AddDays(1), offset),
            IsAllDay = true,
            ReminderMinutesBeforeStart = 60
        });

        var now = new DateTimeOffset(day.AddHours(8), offset);
        await service.CheckDueRemindersAsync(now);

        var notification = Assert.Single(notifications);
        Assert.Equal(now, notification.RemindAt);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_DoesNotTriggerForFinishedAllDayEvent()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var notifications = new List<ReminderNotification>();
        service.ReminderTriggered += notification =>
        {
            notifications.Add(notification);
            return Task.CompletedTask;
        };

        var day = new DateTime(2026, 5, 17);
        var offset = TimeZoneInfo.Local.GetUtcOffset(day);
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Finished all day",
            CalendarId = "primary",
            Start = new DateTimeOffset(day, offset),
            End = new DateTimeOffset(day.AddDays(1), offset),
            IsAllDay = true,
            ReminderMinutesBeforeStart = 60
        });

        await service.CheckDueRemindersAsync(new DateTimeOffset(day.AddDays(1).AddHours(9), offset));

        Assert.Empty(notifications);
        Assert.Contains(service.CurrentDiagnostics.Candidates, item =>
            item.Title == "Finished all day"
            && item.IsDue
            && item.Reason == "終了済みの予定");
    }

    [Fact]
    public async Task LoadHistoryAsync_ReturnsEmptyWhenStoredJsonIsCorrupt()
    {
        var repository = await CreateRepositoryAsync();
        await repository.SaveSettingValueAsync("reminder:history", "{not-json");
        var service = new ReminderNotificationService(repository);

        var history = await service.LoadHistoryAsync();

        Assert.Empty(history);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_RecoversFromCorruptStateJson()
    {
        var repository = await CreateRepositoryAsync();
        await repository.SaveSettingValueAsync("reminder:fired", "{not-json");
        await repository.SaveSettingValueAsync("reminder:snoozed", "{not-json");
        var service = new ReminderNotificationService(repository);
        var notifications = new List<ReminderNotification>();
        service.ReminderTriggered += notification =>
        {
            notifications.Add(notification);
            return Task.CompletedTask;
        };

        var start = new DateTimeOffset(2026, 5, 17, 10, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Recovered",
            CalendarId = "primary",
            Start = start,
            End = start.AddHours(1),
            ReminderMinutesBeforeStart = 0
        });

        await service.CheckDueRemindersAsync(start);

        Assert.Single(notifications);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_DoesNotThrowWhenNotificationDispatchFails()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        service.ReminderTriggered += _ => throw new InvalidOperationException("notification failed");

        var start = new DateTimeOffset(2026, 5, 17, 11, 0, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Throwing handler",
            CalendarId = "primary",
            Start = start,
            End = start.AddHours(1),
            ReminderMinutesBeforeStart = 0
        });

        await service.CheckDueRemindersAsync(start);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_HoldsAutomaticRetryWhenNotificationOutcomeIsUnknown()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var attempts = 0;
        service.ReminderTriggered += _ =>
        {
            attempts++;
            throw new InvalidOperationException("notification failed");
        };

        var start = new DateTimeOffset(2026, 5, 17, 12, 10, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Retry reminder",
            CalendarId = "primary",
            Start = start,
            End = start.AddHours(1),
            ReminderMinutesBeforeStart = 10
        });

        var dueAt = start.AddMinutes(-10);
        await service.CheckDueRemindersAsync(dueAt);
        await service.CheckDueRemindersAsync(dueAt.AddMinutes(1));

        Assert.Equal(1, attempts);
        var history = await service.LoadHistoryAsync();
        var item = Assert.Single(history);
        Assert.False(item.DeliverySucceeded);
        Assert.Equal(1, item.FailureCount);
        Assert.NotNull(item.LastFailedAt);
        var diagnostic = Assert.Single(service.CurrentDiagnostics.Candidates, candidate => candidate.Title == "Retry reminder");
        Assert.Equal("結果不明・自動再送保留", diagnostic.Reason);
        Assert.Equal("通知処理に失敗しました。通知設定を確認してください。", diagnostic.ErrorMessage);
    }

    [Fact]
    public async Task CheckDueRemindersAsync_DoesNotRetryUnknownDeliveryAfterAggregationWindow()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        service.ReminderTriggered += _ => throw new InvalidOperationException("notification failed");

        var start = new DateTimeOffset(2026, 5, 17, 12, 30, 0, TimeSpan.FromHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Retry reminder after window",
            CalendarId = "primary",
            Start = start,
            End = start.AddHours(1),
            ReminderMinutesBeforeStart = 30
        });

        var dueAt = start.AddMinutes(-30);
        await service.CheckDueRemindersAsync(dueAt);
        await service.CheckDueRemindersAsync(dueAt.AddMinutes(6));

        var history = await service.LoadHistoryAsync();
        Assert.Single(history);
        Assert.All(history, item => Assert.False(item.DeliverySucceeded));
        Assert.All(history, item => Assert.Equal(1, item.FailureCount));
    }

    [Fact]
    public async Task ShowTestNotificationAsync_RecordsFailureWhenNoNotifierExists()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);

        var success = await service.ShowTestNotificationAsync();

        Assert.False(success);
        var item = Assert.Single(await service.LoadHistoryAsync());
        Assert.False(item.DeliverySucceeded);
        Assert.Contains("通知方法が設定されていません", item.DeliveryError);
    }

    [Fact]
    public async Task ShowTestNotificationAsync_UsesSuppliedNotifierBeforeSettingsAreSaved()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var notifier = new RecordingNotifier();

        var success = await service.ShowTestNotificationAsync(notifier);

        Assert.True(success);
        Assert.Equal(1, notifier.Count);
        var item = Assert.Single(await service.LoadHistoryAsync());
        Assert.True(item.DeliverySucceeded);
        Assert.Equal(nameof(RecordingNotifier), item.DeliveryMethod);
    }

    [Fact]
    public async Task ShowTestNotificationAsync_StoresNotifierMetadataInHistory()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var notifier = new MetadataNotifier();

        var success = await service.ShowTestNotificationAsync(notifier);

        Assert.True(success);
        var item = Assert.Single(await service.LoadHistoryAsync());
        Assert.Equal("Toast + MessageBox", item.DeliveryMethod);
        Assert.True(item.UsedMessageBoxFallback);
        Assert.Equal(MessageBoxNotificationRole.Fallback, item.MessageBoxRole);
        Assert.True(item.ToastVerified);
        Assert.Equal("Ready", item.ToastStatus);
        Assert.Equal(ReminderSoundStatus.Played, item.SoundStatus);
        Assert.Null(item.SoundError);
        Assert.Contains("verified", item.DeliveryStatusText);
    }

    [Fact]
    public async Task ShowTestNotificationDetailedAsync_ReturnsDispatchMetadata()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var notifier = new MetadataNotifier();

        var result = await service.ShowTestNotificationDetailedAsync(notifier);

        Assert.True(result.Succeeded);
        Assert.Equal("Toast + MessageBox", result.DeliveryMethod);
        Assert.True(result.UsedMessageBoxFallback);
        Assert.Equal(MessageBoxNotificationRole.Fallback, result.MessageBoxRole);
        Assert.True(result.ToastVerified);
        Assert.Equal("Ready", result.ToastStatus);
        Assert.Equal(ReminderSoundStatus.Played, result.SoundStatus);
        Assert.Null(result.SoundError);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public async Task ShowTestNotificationDetailedAsync_TreatsMessageBoxPrimaryAsNotFallback()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var notifier = new PrimaryMessageBoxMetadataNotifier();

        var result = await service.ShowTestNotificationDetailedAsync(notifier);

        Assert.True(result.Succeeded);
        Assert.False(result.UsedMessageBoxFallback);
        Assert.Equal(MessageBoxNotificationRole.Primary, result.MessageBoxRole);
        var item = Assert.Single(await service.LoadHistoryAsync());
        Assert.Equal("MessageBox通知", item.MessageBoxRoleText);
    }

    [Fact]
    public async Task FallbackReminderNotifier_MarksMessageBoxFallbackOnlyWhenPrimaryFails()
    {
        var primary = new ThrowingMetadataNotifier();
        var fallback = new PrimaryMessageBoxMetadataNotifier();
        var notifier = new FallbackReminderNotifier(primary, fallback);

        await notifier.ShowAsync(CreateTestNotification());

        Assert.True(notifier.UsedMessageBoxFallback);
        Assert.Equal(MessageBoxNotificationRole.Fallback, notifier.MessageBoxRole);
        Assert.Contains("failed ->", notifier.DeliveryMethodName);
    }

    [Fact]
    public async Task FallbackReminderNotifier_MarksMessageBoxAfterToastWhenAlwaysShownAfterPrimarySuccess()
    {
        var primary = new MetadataNotifier();
        var fallback = new PrimaryMessageBoxMetadataNotifier();
        var notifier = new FallbackReminderNotifier(primary, fallback, alwaysShowFallback: true);

        await notifier.ShowAsync(CreateTestNotification());

        Assert.False(notifier.UsedMessageBoxFallback);
        Assert.Equal(MessageBoxNotificationRole.AfterToast, notifier.MessageBoxRole);
        Assert.Contains("+", notifier.DeliveryMethodName);
    }

    [Fact]
    public async Task FallbackReminderNotifier_DoesNotRetryFallbackWhenFallbackAfterPrimarySuccessFails()
    {
        var fallback = new ThrowingCountingNotifier();
        var notifier = new FallbackReminderNotifier(new MetadataNotifier(), fallback, alwaysShowFallback: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => notifier.ShowAsync(CreateTestNotification()));

        Assert.Equal(1, fallback.Count);
    }

    [Fact]
    public async Task CustomPopupReminderNotifier_ReportsPopupDeliveryWithoutMessageBoxFallback()
    {
        var displayed = false;
        var notifier = new CustomPopupReminderNotifier(
            (_, _, _) =>
            {
                displayed = true;
                return Task.CompletedTask;
            });

        await notifier.ShowAsync(CreateTestNotification());

        Assert.True(displayed);
        Assert.Equal("CustomPopup", notifier.DeliveryMethodName);
        Assert.False(notifier.UsedMessageBoxFallback);
        Assert.Equal(MessageBoxNotificationRole.None, notifier.MessageBoxRole);
    }

    [Fact]
    public async Task CustomReminderPopupWindow_SourceDoesNotCreateSnoozeButtons()
    {
        var sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            "FavGCalSchedulerClone.App",
            "Services",
            "CustomReminderPopupWindow.cs"));

        var source = await File.ReadAllTextAsync(sourcePath);

        Assert.DoesNotContain("CreateSnoozeButton", source);
        Assert.DoesNotContain("5分後", source);
        Assert.DoesNotContain("10分後", source);
    }

    [Fact]
    public async Task ShowTestNotificationDetailedAsync_RecordsMissingSoundFileWithoutFailingNotification()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var inner = new RecordingNotifier();
        var notifier = new SoundReminderNotifier(inner, "C:\\missing\\notify.wav", 80, _ => false, (_, _) => throw new InvalidOperationException("should not play"));

        var result = await service.ShowTestNotificationDetailedAsync(notifier);

        Assert.True(result.Succeeded);
        Assert.Equal(ReminderSoundStatus.MissingFile, result.SoundStatus);
        Assert.DoesNotContain("notify.wav", result.SoundError ?? "", StringComparison.Ordinal);
        var item = Assert.Single(await service.LoadHistoryAsync());
        Assert.Contains("ファイルなし", item.SoundStatusText);
    }

    [Fact]
    public async Task ShowTestNotificationDetailedAsync_RecordsSoundPlaybackFailureWithoutFailingNotification()
    {
        var repository = await CreateRepositoryAsync();
        var service = new ReminderNotificationService(repository);
        var inner = new RecordingNotifier();
        var notifier = new SoundReminderNotifier(inner, "C:\\sound\\notify.wav", 80, _ => true, (_, _) => throw new InvalidOperationException("audio failed"));

        var result = await service.ShowTestNotificationDetailedAsync(notifier);

        Assert.True(result.Succeeded);
        Assert.Equal(ReminderSoundStatus.Failed, result.SoundStatus);
        Assert.DoesNotContain("audio failed", result.SoundError ?? "", StringComparison.Ordinal);
        var item = Assert.Single(await service.LoadHistoryAsync());
        Assert.Contains("再生失敗", item.SoundStatusText);
    }

    private async Task<CalendarRepository> CreateRepositoryAsync()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        return repository;
    }

    private static ReminderNotification CreateTestNotification()
    {
        var now = DateTimeOffset.Now;
        return new ReminderNotification("test:key", "test", "Test", "today", now, now, now, GoogleCalendarDefaults.PrimaryCalendarId, false);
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

    private sealed class MetadataNotifier : IReminderNotifier, IReminderNotifierMetadata
    {
        public string DeliveryMethodName => "Toast + MessageBox";
        public bool UsedMessageBoxFallback => true;
        public MessageBoxNotificationRole MessageBoxRole => MessageBoxNotificationRole.Fallback;
        public bool ToastVerified => true;
        public string? ToastStatus => "Ready";
        public ReminderSoundStatus SoundStatus => ReminderSoundStatus.Played;
        public string? SoundError => "played";

        public Task ShowAsync(ReminderNotification notification, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class PrimaryMessageBoxMetadataNotifier : IReminderNotifier, IReminderNotifierMetadata
    {
        public string DeliveryMethodName => "MessageBox";
        public bool UsedMessageBoxFallback => false;
        public MessageBoxNotificationRole MessageBoxRole => MessageBoxNotificationRole.Primary;
        public bool ToastVerified => false;
        public string? ToastStatus => null;
        public ReminderSoundStatus SoundStatus => ReminderSoundStatus.NotConfigured;
        public string? SoundError => null;

        public Task ShowAsync(ReminderNotification notification, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingMetadataNotifier : IReminderNotifier, IReminderNotifierMetadata
    {
        public string DeliveryMethodName => "WindowsToast";
        public bool UsedMessageBoxFallback => false;
        public MessageBoxNotificationRole MessageBoxRole => MessageBoxNotificationRole.None;
        public bool ToastVerified => false;
        public string? ToastStatus => "トースト通知未確認";
        public ReminderSoundStatus SoundStatus => ReminderSoundStatus.NotConfigured;
        public string? SoundError => null;

        public Task ShowAsync(ReminderNotification notification, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("toast failed");
        }
    }

    private sealed class ThrowingCountingNotifier : IReminderNotifier
    {
        public int Count { get; private set; }

        public Task ShowAsync(ReminderNotification notification, CancellationToken cancellationToken = default)
        {
            Count++;
            throw new InvalidOperationException("fallback failed");
        }
    }
}
