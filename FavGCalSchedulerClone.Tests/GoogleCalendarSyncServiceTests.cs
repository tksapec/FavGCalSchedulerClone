using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Repositories;
using FavGCalSchedulerClone.App.Services;
using System.Reflection;
using System.Text.Json;
#if !CORE_RUNTIME_TESTS
using FavGCalSchedulerClone.App.ViewModels;
using GoogleCalendarSyncService = FavGCalSchedulerClone.App.Services.GoogleCalendarSyncService;
#else
using GoogleCalendarSyncService = FavGCalSchedulerClone.App.Services.GoogleCalendarSyncEngine;
#endif
using Google;
using Google.Apis.Calendar.v3.Data;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Tests;

public sealed class GoogleCalendarSyncServiceTests : IAsyncLifetime
{
    private readonly TestTempDirectory _tempFiles = new("renewal-google-sync");
#if !CORE_RUNTIME_TESTS
    private readonly List<MainViewModel> _viewModels = [];
#endif

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
#if !CORE_RUNTIME_TESTS
        foreach (var viewModel in _viewModels)
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
#endif
        _tempFiles.Dispose();
    }

#if !CORE_RUNTIME_TESTS
    private MainViewModel Track(MainViewModel viewModel)
    {
        _viewModels.Add(viewModel);
        return viewModel;
    }
#endif

    [Fact]
    public async Task SyncAsync_ChangedOAuthClientIdRequiresReconfirmationBeforeAnyWrite()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { OAuthClientId = "synthetic-client-b" };
        var settings = CreateSettings("work");
        settings.GoogleCalendarSyncBinding = settings.GoogleCalendarSyncBinding! with
        {
            OAuthClientId = "synthetic-client-a"
        };
        var local = new CalendarEvent
        {
            Id = "oauth-client-binding",
            CalendarId = "work",
            Title = "synthetic event",
            Start = new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);

        var exception = await Assert.ThrowsAsync<GoogleCalendarBindingException>(() =>
            new GoogleCalendarSyncService(repository, api).SyncDirtyEventsAsync(settings, new HashSet<string> { local.Id }));

        Assert.Equal(GoogleCalendarBindingIssue.ReconfirmationRequired, exception.Issue);
        Assert.Empty(api.Operations);
        var unchanged = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(local.Id));
        Assert.True(unchanged.IsDirty);
        Assert.Null(await repository.GetSyncTokenAsync("work"));
    }

    [Fact]
    public async Task SyncAsync_ReusedTokenForDifferentPrimaryAccountIsRejectedBeforeAnyWrite()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi
        {
            OAuthClientId = "synthetic-client-a",
            PrimaryCalendarId = "other-owner@example.test"
        };
        var settings = CreateSettings("work");
        settings.GoogleCalendarSyncBinding = settings.GoogleCalendarSyncBinding! with
        {
            OAuthClientId = "synthetic-client-a",
            PrimaryCalendarId = "owner@example.test"
        };
        var local = new CalendarEvent
        {
            Id = "oauth-account-binding",
            CalendarId = "work",
            Title = "synthetic event",
            Start = new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);

        var exception = await Assert.ThrowsAsync<GoogleCalendarBindingException>(() =>
            new GoogleCalendarSyncService(repository, api).SyncDirtyEventsAsync(settings, new HashSet<string> { local.Id }));

        Assert.Equal(GoogleCalendarBindingIssue.Mismatch, exception.Issue);
        Assert.Empty(api.Operations);
        var unchanged = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(local.Id));
        Assert.True(unchanged.IsDirty);
        Assert.Null(await repository.GetSyncTokenAsync("work"));
    }

    [Fact]
    public async Task SyncAsync_TodoPushLocalDisablesGoogleRemindersWithOneUpdate()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "todo-one-update",
            CalendarId = "work",
            GoogleEventId = "todo-one-update-remote",
            LastSyncedGoogleEtag = "etag-before",
            Title = "#todoA0% local",
            Start = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 2, 0, 0, 0, TimeSpan.Zero),
            IsAllDay = true,
            IsTodoLike = true,
            IsDirty = true,
            DirtyFields = "Title",
            ReminderMinutesBeforeStart = 30,
            IsAppReminderEnabled = true,
            AppReminderMinutesBeforeStart = [30]
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            ETag = local.LastSyncedGoogleEtag,
            Summary = "#todoA0% remote",
            Start = new EventDateTime { Date = "2026-08-01" },
            End = new EventDateTime { Date = "2026-08-02" },
            Status = "confirmed",
            Reminders = new Event.RemindersData
            {
                UseDefault = false,
                Overrides = [new EventReminder { Method = "popup", Minutes = 30 }]
            }
        });

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal(1, result.Pushed);
        Assert.Single(api.Operations, operation => operation == $"update:work:{local.GoogleEventId}");
        var remote = api.EventsByCalendar["work"][local.GoogleEventId];
        Assert.False(remote.Reminders!.UseDefault);
        Assert.Empty(remote.Reminders.Overrides!);
        var stored = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(local.Id));
        Assert.False(stored.IsDirty);
        Assert.Empty(stored.AppReminderMinutesBeforeStart);
        Assert.Null(stored.ReminderMinutesBeforeStart);
        Assert.NotEqual("etag-before", stored.LastSyncedGoogleEtag);
    }

    [Fact]
    public async Task PreviewAsync_ListFailureIsReportedWithoutChangingLocalStateOrToken()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnList = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferGoogle;
        var local = new CalendarEvent
        {
            Id = "preview-list-failure", CalendarId = "work", Title = "local dirty",
            Start = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero), IsDirty = true
        };
        await repository.SaveEventAsync(local);
        await repository.SaveSyncTokenAsync("work", "keep-token");

        var preview = await new GoogleCalendarSyncService(repository, api).PreviewAsync(settings);

        Assert.Equal(SyncConflictPolicy.PreferGoogle, preview.ConflictPolicy);
        var error = Assert.Single(preview.ErrorItems);
        Assert.Equal("新規登録の確認待ち", error.Title);
        Assert.Contains("以前にGoogleへ登録済みか判定できない", error.Detail);
        Assert.Empty(preview.PushItems);
        Assert.Empty(preview.PullItems);
        Assert.Empty(preview.DeleteItems);
        Assert.Empty(preview.ConflictItems);
        Assert.Equal("keep-token", await repository.GetSyncTokenAsync("work"));
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
    }

    [Fact]
    public async Task PreviewAsync_DirtyLookupFailureIsReportedAndNotPlannedForPush()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnGet = true };
        var settings = CreateSettings("work");
        var original = new CalendarEvent
        {
            Id = "preview-get-failure", CalendarId = "work", GoogleEventId = "missing-from-list",
            LastSyncedGoogleEtag = "etag-before", Title = "営業会議", Description = "変更前",
            Start = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero), IsDirty = false
        };
        await repository.UpsertSyncedEventAsync(original);

        var local = await repository.FindEventByIdAsync(original.Id);
        Assert.NotNull(local);
        Assert.False(local.IsDirty);
        Assert.NotNull(local.GoogleEventId);

        local.Description = "変更後";
        local.IsDirty = true;
        await repository.SaveEventAsync(local);

        var storedDirty = await repository.FindEventByIdAsync(original.Id);
        Assert.NotNull(storedDirty);
        Assert.True(storedDirty.IsDirty);
        Assert.Equal("Description", storedDirty.DirtyFields);

        var preview = await new GoogleCalendarSyncService(repository, api).PreviewAsync(settings);

        var error = Assert.Single(preview.ErrorItems);
        Assert.Equal(original.Id, error.LocalId);
        Assert.Equal(original.GoogleEventId, error.GoogleEventId);
        Assert.Equal("Description", error.ChangeFields);
        Assert.Contains("今回の同期対象から除外", error.Detail);
        Assert.Empty(preview.PushItems);
        Assert.Empty(preview.PullItems);
        Assert.Empty(preview.DeleteItems);
        Assert.Empty(preview.ConflictItems);
        Assert.DoesNotContain(api.Operations, operation => operation.StartsWith("update:", StringComparison.Ordinal));
        Assert.Null(await repository.GetSyncTokenAsync("work"));

        var afterPreview = await repository.FindEventByIdAsync(original.Id);
        Assert.NotNull(afterPreview);
        Assert.True(afterPreview.IsDirty);
        Assert.Equal("Description", afterPreview.DirtyFields);
    }

    [Fact]
    public void ResolveNotFoundAction_HoldsMissingDeletionForResolution()
    {
        var action = GoogleCalendarSyncService.ResolveNotFoundAction(new CalendarEvent { IsDeleted = true });

        Assert.Equal(GoogleNotFoundSyncAction.HoldForResolution, action);
    }

    [Fact]
    public void ResolveNotFoundAction_HoldsRemoteForLocalEdit()
    {
        var action = GoogleCalendarSyncService.ResolveNotFoundAction(new CalendarEvent { IsDeleted = false });

        Assert.Equal(GoogleNotFoundSyncAction.HoldForResolution, action);
    }

    [Fact]
    public async Task LoadCachedEventColorPaletteAsync_ReturnsSavedGoogleColors()
    {
        var repository = new CalendarRepository(Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        await repository.SaveSettingValueAsync(
            "google-event-color-palette",
            """{"5":{"Background":"#123456","Foreground":"#FEDCBA"}}""");
        var service = new GoogleCalendarSyncService(repository, new FakeGoogleCalendarApi());

        var palette = await service.LoadCachedEventColorPaletteAsync();

        Assert.Equal("#123456", palette["5"].Background);
        Assert.Equal("#FEDCBA", palette["5"].Foreground);
    }

    [Theory]
    [InlineData(SyncConflictPolicy.SkipLocalDirty, false)]
    [InlineData(SyncConflictPolicy.PreferLocal, false)]
    [InlineData(SyncConflictPolicy.PreferGoogle, true)]
    public void ShouldApplyRemoteChange_ProtectsDirtyLocalEventsByDefault(SyncConflictPolicy policy, bool expected)
    {
        var local = new CalendarEvent { IsDirty = true };

        var apply = GoogleCalendarSyncService.ShouldApplyRemoteChange(local, policy);

        Assert.Equal(expected, apply);
    }

    [Fact]
    public void ShouldApplyRemoteChange_AllowsCleanLocalEvents()
    {
        var local = new CalendarEvent { IsDirty = false };

        Assert.True(GoogleCalendarSyncService.ShouldApplyRemoteChange(local, SyncConflictPolicy.SkipLocalDirty));
    }

    [Fact]
    public async Task RecordFailedSyncAsync_AlwaysStoresLastResult()
    {
        var repository = new CalendarRepository(Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new GoogleCalendarSyncService(repository, new FakeGoogleCalendarApi());

        await service.RecordFailedSyncAsync("network failure", keepHistory: false);
        var diagnostics = await service.LoadDiagnosticsAsync(new AppSettings());

        Assert.NotNull(diagnostics.LastResult);
        Assert.Equal(1, diagnostics.LastResult.Failed);
        Assert.Equal($"同期結果: {diagnostics.LastResult.SummaryText}。診断の詳細を確認してください。", diagnostics.LastResult.Message);
        Assert.Single(diagnostics.History);
    }

    [Fact]
    public async Task RecordFailedSyncAsync_KeepsHistoryWhenEnabled()
    {
        var repository = new CalendarRepository(Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new GoogleCalendarSyncService(repository, new FakeGoogleCalendarApi());

        await service.RecordFailedSyncAsync("first", keepHistory: true);
        await service.RecordFailedSyncAsync("second", keepHistory: true);
        var diagnostics = await service.LoadDiagnosticsAsync(new AppSettings());

        Assert.Equal(2, diagnostics.History.Count);
        Assert.Equal($"同期結果: {diagnostics.LastResult!.SummaryText}。診断の詳細を確認してください。", diagnostics.LastResult.Message);
        Assert.All(diagnostics.History, item => Assert.StartsWith("同期結果: ", item.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SyncAsync_HoldsUnlinkedDirtyEventBeforeReadingOrWritingRemoteEvents()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "local create",
            Start = new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(local);
        var service = new GoogleCalendarSyncService(repository, api);

        var result = await service.SyncAsync(settings);
        var created = (await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1))).Single();
        Assert.Equal(1, result.Failed);
        Assert.True(created.IsDirty);
        Assert.Null(created.GoogleEventId);
        Assert.Empty(api.Operations);
        Assert.Empty(api.Operations);
    }

    [Fact]
    public async Task SyncAsync_HoldsDuplicateLocalGoogleIdsBeforePullOrTokenChange()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "duplicate-local-a", CalendarId = "work", GoogleEventId = "duplicate-remote",
            Title = "first", Start = new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero), IsDirty = false
        });
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "duplicate-local-b", CalendarId = "work", GoogleEventId = "duplicate-remote",
            Title = "second", Start = new DateTimeOffset(2026, 1, 3, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 3, 10, 0, 0, TimeSpan.Zero), IsDirty = false
        });
        await repository.SaveSyncTokenAsync("work", "retain-duplicate-token");

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal(1, result.Failed);
        Assert.Empty(api.Operations);
        Assert.Equal("retain-duplicate-token", await repository.GetSyncTokenAsync("work"));
        Assert.Equal(2, (await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue)).Count);
    }

    [Fact]
    public async Task SyncAsync_HoldsDuplicatesAcrossPrimaryAliasAndConcretePrimary()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("owner@example.test");
        foreach (var (id, calendarId) in new[] { ("alias-primary", "primary"), ("real-primary", "owner@example.test") })
        {
            await repository.SaveEventAsync(new CalendarEvent
            {
                Id = id, CalendarId = calendarId, GoogleEventId = "same-primary-event", Title = id,
                Start = new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.Zero),
                End = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero), IsDirty = false
            });
        }
        await repository.SaveSyncTokenAsync("owner@example.test", "keep-token");

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal(1, result.Failed);
        Assert.DoesNotContain(api.Operations, item => item.StartsWith("insert:", StringComparison.Ordinal)
            || item.StartsWith("update:", StringComparison.Ordinal) || item.StartsWith("delete", StringComparison.Ordinal));
        Assert.Equal("keep-token", await repository.GetSyncTokenAsync("owner@example.test"));
        Assert.Equal(2, (await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue)).Count);
    }

    [Fact]
    public async Task SyncAsync_NewEventWithIntentUsesStableIdAndAtomicallyLinksLocalEvent()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            Id = "stable-create-event",
            CalendarId = "work",
            Title = "intent backed create",
            Start = new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        var stored = (await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1))).Single();
        var operation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        var remote = Assert.Single(api.EventsByCalendar["work"].Values);
        Assert.Equal(1, result.Pushed);
        Assert.False(stored.IsDirty);
        Assert.Equal(operation.OperationId, stored.GoogleEventId);
        Assert.Equal(operation.OperationId, remote.Id);
        Assert.Equal(operation.Marker, remote.ExtendedProperties?.Private__?["favgcalschedulerclone_operation_marker"]);
        Assert.Equal(SyncCreateOperationState.Confirmed, operation.State);
        Assert.False(string.IsNullOrWhiteSpace(stored.LastSyncedGoogleEtag));
        var snapshot = Assert.IsType<SyncEventSnapshot>(await repository.FindSyncEventSnapshotAsync(
            local.Id, operation.AccountBindingId!, operation.CalendarId!, operation.RemoteEventId!));
        Assert.Equal(2, snapshot.SchemaVersion);
        Assert.Equal(remote.Summary, System.Text.Json.JsonDocument.Parse(snapshot.FieldsJson).RootElement.GetProperty("Summary").GetString());
    }

    [Fact]
    public async Task SyncAsync_DeletingReadyUnsentCreateCancelsIntentWithoutPosting()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            Id = "ready-create-deleted", CalendarId = "work", Title = "delete before send",
            Start = new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero)
        };
        var operation = SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local)));
        await repository.SaveNewEventWithCreateOperationAsync(local, operation);
        var pending = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        var remoteId = pending.OperationId;
        var marker = pending.Marker;
        var readyPayload = GoogleEventMapper.ToGoogleEvent(local);
        readyPayload.Id = remoteId;
        readyPayload.ExtendedProperties = new Event.ExtendedPropertiesData
        {
            Private__ = new Dictionary<string, string> { ["favgcalschedulerclone_operation_marker"] = marker }
        };
        var ready = pending with
        {
            State = SyncCreateOperationState.Ready,
            AccountBindingId = settings.GoogleCalendarSyncBinding!.BindingId,
            CalendarId = "work",
            RemoteEventId = remoteId,
            PayloadJson = System.Text.Json.JsonSerializer.Serialize(readyPayload)
        };
        Assert.True(await repository.TryPrepareSyncCreateOperationAsync(ready, pending.UpdatedAtUtcTicks, pending.LocalRevisionUtcTicks));

        var deleted = (await repository.FindEventByIdAsync(local.Id))!;
        deleted.IsDeleted = true;
        deleted.IsDirty = true;
        await repository.SaveEventAsync(deleted);

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        var stored = (await repository.FindEventByIdAsync(local.Id))!;
        var cancelled = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(0, result.Failed);
        Assert.False(stored.IsDirty);
        Assert.True(stored.IsDeleted);
        Assert.Equal(SyncCreateOperationState.Held, cancelled.State);
        Assert.Contains("Cancelled before any Google request", cancelled.Diagnostic);
        Assert.DoesNotContain(api.Operations, item => item.StartsWith("insert:", StringComparison.Ordinal));
        Assert.Empty(api.EventsByCalendar.GetValueOrDefault("work", []));
    }

    [Fact]
    public async Task SyncAsync_AfterInsertResponseLossRecoversSameStableIdAfterRestart()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowAfterInsertCommit = true, ThrowOnGet = true };
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            Id = "lost-response-create",
            CalendarId = "work",
            Title = "response lost",
            Start = new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        var first = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);
        var uncertain = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(1, first.Failed);
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown, uncertain.State);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
        Assert.Single(api.EventsByCalendar["work"]);

        api.ThrowOnGet = false;
        api.ThrowAfterInsertCommit = false;
        var recovered = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        var stored = (await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1))).Single();
        var confirmed = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(0, recovered.Failed);
        Assert.Equal(SyncCreateOperationState.Confirmed, confirmed.State);
        Assert.Equal(confirmed.OperationId, stored.GoogleEventId);
        Assert.False(stored.IsDirty);
        Assert.Single(api.EventsByCalendar["work"]);
        Assert.Single(api.Operations, item => item.StartsWith("insert:work:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SyncAsync_409ForSameStableIdRecoversOnlyWhenMarkerMatches()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowConflictOnInsert = true };
        var settings = CreateSettings("work");
        var local = CreateEventForStableCreate("conflict-create", "conflict title");
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        var operation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        var existing = GoogleEventMapper.ToGoogleEvent(local);
        existing.Id = operation.OperationId;
        existing.ETag = "conflict-etag";
        existing.ExtendedProperties = new Event.ExtendedPropertiesData
        {
            Private__ = new Dictionary<string, string> { ["favgcalschedulerclone_operation_marker"] = operation.Marker }
        };
        api.UpsertRemote("work", existing);

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        var linked = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(local.Id));
        var confirmed = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(0, result.Failed);
        Assert.Equal(SyncCreateOperationState.Confirmed, confirmed.State);
        Assert.Equal(operation.OperationId, linked.GoogleEventId);
        Assert.False(linked.IsDirty);
        Assert.Equal(1, api.InsertAttempts);
        Assert.Single(api.EventsByCalendar["work"]);
        Assert.DoesNotContain(await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1)), item => item.Id.StartsWith("g:work:", StringComparison.Ordinal));
        Assert.Contains($"get:work:{operation.OperationId}", api.Operations);
    }

    [Fact]
    public async Task SyncAsync_409MarkerMismatchAnd404NeverAllocateAnotherCreate()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowConflictOnInsert = true };
        var settings = CreateSettings("work");
        var local = CreateEventForStableCreate("conflict-mismatch-create", "local title");
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        var operation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        var collision = GoogleEventMapper.ToGoogleEvent(local);
        collision.Id = operation.OperationId;
        collision.Summary = "different owner";
        collision.ExtendedProperties = new Event.ExtendedPropertiesData
        {
            Private__ = new Dictionary<string, string> { ["favgcalschedulerclone_operation_marker"] = Guid.NewGuid().ToString("N") }
        };
        api.UpsertRemote("work", collision);

        var conflict = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal(1, conflict.Failed);
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown,
            Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id)).State);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
        Assert.Single(api.EventsByCalendar["work"]);
        Assert.Equal(1, api.InsertAttempts);
    }

    [Fact]
    public async Task SyncAsync_CreateResultUnknown404RemainsOutcomeUnknownWithoutRetryingPost()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnInsert = true };
        var settings = CreateSettings("work");
        var local = CreateEventForStableCreate("create-404", "no remote event");
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        var first = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);
        Assert.Equal(1, first.Failed);
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown,
            Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id)).State);

        api.ThrowOnInsert = false;
        var retry = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal(1, retry.Failed);
        Assert.Equal(1, api.InsertAttempts);
        Assert.Empty(api.EventsByCalendar.GetValueOrDefault("work", []));
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
    }

    [Fact]
    public async Task ReconcileUnknownCreate_RequiresApprovalAndAtomicallyConfirmsSameStableId()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowAfterInsertCommit = true, ThrowOnGet = true };
        var settings = CreateSettings("work");
        var local = CreateEventForStableCreate("reconcile-approved", "reconcile me");
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        var service = new GoogleCalendarSyncService(repository, api);
        var first = await service.SyncAsync(settings);
        Assert.Equal(1, first.Failed);
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown,
            Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id)).State);

        api.ThrowOnGet = false;
        api.ThrowAfterInsertCommit = false;
        var preview = await service.PreviewCreateReconciliationAsync(settings, local.Id);
        Assert.True(preview.CanConfirm, preview.Message);
        Assert.Equal(local.Id, preview.LocalEventId);
        Assert.Equal(preview.OperationId, preview.StableRemoteId);
        Assert.Equal(1, api.InsertAttempts);

        Assert.False(await service.ConfirmCreateReconciliationAsync(settings, preview, userApproved: false));
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown,
            Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id)).State);
        Assert.Null((await repository.FindEventByIdAsync(local.Id))!.GoogleEventId);

        Assert.True(await service.ConfirmCreateReconciliationAsync(settings, preview, userApproved: true));
        var stored = (await repository.FindEventByIdAsync(local.Id))!;
        var operation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(preview.OperationId, stored.GoogleEventId);
        Assert.False(stored.IsDirty);
        Assert.Equal(SyncCreateOperationState.Confirmed, operation.State);
        Assert.Equal(1, api.InsertAttempts);
    }

    [Fact]
    public async Task ReconcileUnknownCreate_RefusesApprovalWhenLocalRevisionChangesAfterPreview()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowAfterInsertCommit = true, ThrowOnGet = true };
        var settings = CreateSettings("work");
        var local = CreateEventForStableCreate("reconcile-stale-local", "original");
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        var service = new GoogleCalendarSyncService(repository, api);
        await service.SyncAsync(settings);
        api.ThrowOnGet = false;
        api.ThrowAfterInsertCommit = false;
        var preview = await service.PreviewCreateReconciliationAsync(settings, local.Id);
        Assert.True(preview.CanConfirm, preview.Message);

        var changed = (await repository.FindEventByIdAsync(local.Id))!;
        changed.Title = "edited after preview";
        changed.UpdatedAt = DateTimeOffset.UtcNow.AddSeconds(1);
        changed.IsDirty = true;
        await repository.SaveEventAsync(changed);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ConfirmCreateReconciliationAsync(settings, preview, userApproved: true));
        var remains = (await repository.FindEventByIdAsync(local.Id))!;
        Assert.Null(remains.GoogleEventId);
        Assert.True(remains.IsDirty);
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown,
            Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id)).State);
        Assert.Equal(1, api.InsertAttempts);
    }

    [Fact]
    public async Task ReconcileHeldCreate_RequiresStableIdMarkerAndOriginalPayloadBeforeConfirming()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowAfterInsertCommit = true, ThrowOnGet = true };
        var settings = CreateSettings("work");
        var local = CreateEventForStableCreate("reconcile-held-create", "held original title");
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        var service = new GoogleCalendarSyncService(repository, api);

        var initial = await service.SyncAsync(settings);
        var pending = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(1, initial.Failed);
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown, pending.State);

        api.ThrowOnGet = false;
        api.ThrowAfterInsertCommit = false;
        api.EventsByCalendar["work"][pending.OperationId].Summary = "temporary remote mismatch";
        var mismatch = await service.SyncAsync(settings);
        var held = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(1, mismatch.Failed);
        Assert.Equal(SyncCreateOperationState.Held, held.State);
        var heldLocal = (await repository.FindEventByIdAsync(local.Id))!;
        Assert.Equal(pending.OperationId, heldLocal.GoogleEventId);
        Assert.True(heldLocal.IsDirty);

        var mismatchedPreview = await service.PreviewCreateReconciliationAsync(settings, local.Id);
        Assert.False(mismatchedPreview.CanConfirm);
        Assert.Contains("送信payloadと異なる", mismatchedPreview.Message, StringComparison.Ordinal);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);

        api.EventsByCalendar["work"][pending.OperationId].Summary = local.Title;
        api.EventsByCalendar["work"][pending.OperationId].ETag = "etag-restored-to-payload";
        var preview = await service.PreviewCreateReconciliationAsync(settings, local.Id);
        Assert.True(preview.CanConfirm, preview.Message);
        Assert.Equal(nameof(SyncCreateOperationState.Held), preview.State);

        Assert.True(await service.ConfirmCreateReconciliationAsync(settings, preview, userApproved: true));
        var stored = (await repository.FindEventByIdAsync(local.Id))!;
        var confirmed = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(pending.OperationId, stored.GoogleEventId);
        Assert.False(stored.IsDirty);
        Assert.Equal(SyncCreateOperationState.Confirmed, confirmed.State);
        Assert.Equal(1, api.InsertAttempts);
        Assert.DoesNotContain(api.Operations, operation => operation.StartsWith("update:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReconcileUnknownCreate_RefusesWhenStableIdIsAlreadyMappedToAnotherLocalEvent()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowAfterInsertCommit = true, ThrowOnGet = true };
        var settings = CreateSettings("work");
        var local = CreateEventForStableCreate("reconcile-duplicate-map", "reconcile me");
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        var service = new GoogleCalendarSyncService(repository, api);
        await service.SyncAsync(settings);
        var operation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown, operation.State);

        var duplicate = CreateEventForStableCreate("duplicate-local-map", "another local event");
        duplicate.GoogleEventId = operation.OperationId;
        await repository.SaveEventAsync(duplicate);

        var preview = await service.PreviewCreateReconciliationAsync(settings, local.Id);

        Assert.False(preview.CanConfirm);
        Assert.Contains("別のローカル予定", preview.Message, StringComparison.Ordinal);
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown,
            Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id)).State);
        Assert.Null((await repository.FindEventByIdAsync(local.Id))!.GoogleEventId);
    }

    [Fact]
    public async Task SyncAsync_CancelledRemoteAtStableIdIsNotConfirmedAsCreated()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowConflictOnInsert = true };
        var settings = CreateSettings("work");
        var local = CreateEventForStableCreate("cancelled-create", "should stay local");
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        var operation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        var cancelled = GoogleEventMapper.ToGoogleEvent(local);
        cancelled.Id = operation.OperationId;
        cancelled.Status = "cancelled";
        cancelled.ExtendedProperties = new Event.ExtendedPropertiesData
        {
            Private__ = new Dictionary<string, string> { ["favgcalschedulerclone_operation_marker"] = operation.Marker }
        };
        api.UpsertRemote("work", cancelled);

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal(1, result.Failed);
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown,
            Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id)).State);
        Assert.Null((await repository.FindEventByIdAsync(local.Id))!.GoogleEventId);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
        Assert.Single(api.EventsByCalendar["work"]);
    }

    [Fact]
    public async Task SyncAsync_AfterRestoreReconcilesReadyBackupAgainstRemoteWithoutReposting()
    {
        var directory = Path.Combine(_tempFiles.RootPath, $"restore-create-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        try
        {
            var bindingId = Guid.NewGuid().ToString("N");
            var source = new CalendarRepository(sourcePath);
            await source.InitializeAsync();
            await source.SaveSettingsAsync(new AppSettings
            {
                GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(bindingId, "owner@example.test", DateTimeOffset.UtcNow)
            });
            var local = new CalendarEvent
            {
                Id = "restore-ready", CalendarId = "work", Title = "restore ready",
                Start = new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.Zero),
                End = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero)
            };
            var pending = SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local)));
            await source.SaveNewEventWithCreateOperationAsync(local, pending);
            var operation = Assert.Single(await source.LoadSyncCreateOperationsAsync(local.Id));
            var payload = GoogleEventMapper.ToGoogleEvent(local);
            payload.Id = operation.OperationId;
            payload.ExtendedProperties = new Event.ExtendedPropertiesData
            {
                Private__ = new Dictionary<string, string> { ["favgcalschedulerclone_operation_marker"] = operation.Marker }
            };
            Assert.True(await source.TryPrepareSyncCreateOperationAsync(operation with
            {
                AccountBindingId = bindingId, CalendarId = "work", RemoteEventId = operation.OperationId,
                State = SyncCreateOperationState.Ready, PayloadJson = System.Text.Json.JsonSerializer.Serialize(payload)
            }, operation.UpdatedAtUtcTicks, operation.LocalRevisionUtcTicks));
            await source.SaveSyncTokenAsync("work", "old-token");
            var backup = new BackupService();
            await backup.CreateBackupAsync(sourcePath, backupPath);

            var api = new FakeGoogleCalendarApi();
            api.UpsertRemote("work", payload);
            await backup.RestoreBackupAsync(backupPath, targetPath);
            var restored = new CalendarRepository(targetPath);
            await restored.InitializeAsync();
            var settings = CreateSettings("work");
            settings.GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(bindingId, api.PrimaryCalendarId, DateTimeOffset.UtcNow);

            var result = await new GoogleCalendarSyncService(restored, api).SyncAsync(settings);

            var recoveredLocal = Assert.IsType<CalendarEvent>(await restored.FindEventByIdAsync(local.Id));
            var recoveredOperation = Assert.Single(await restored.LoadSyncCreateOperationsAsync(local.Id));
            Assert.Equal(0, result.Failed);
            Assert.Equal(SyncCreateOperationState.Confirmed, recoveredOperation.State);
            Assert.Equal(operation.OperationId, recoveredLocal.GoogleEventId);
            Assert.False(recoveredLocal.IsDirty);
            Assert.Single(await restored.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1)));
            Assert.NotEqual("old-token", await restored.GetSyncTokenAsync("work"));
            Assert.Null(Assert.Single(api.ListRequests).SyncToken);
            Assert.Single(api.Operations, item => item == $"get:work:{operation.OperationId}");
            Assert.DoesNotContain(api.Operations, item => item.StartsWith("insert:", StringComparison.Ordinal));
            Assert.Single(api.EventsByCalendar["work"]);
        }
        finally
        {
            // The class-owned temp root clears only this fixture's DB pools and files.
        }
    }

    [Fact]
    public async Task SyncAsync_AfterLocalCommitFailureRecoversCreateWithoutSecondInsert()
    {
        var databasePath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(databasePath);
        await repository.InitializeAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            Id = "db-failure-create",
            CalendarId = "work",
            Title = "db failure",
            Start = new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        await using (var connection = new SqliteConnection($"Data Source={databasePath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TRIGGER fail_create_link BEFORE UPDATE OF google_event_id ON events
                WHEN NEW.google_event_id IS NOT NULL
                BEGIN SELECT RAISE(ABORT, 'synthetic local commit failure'); END;
                """;
            await command.ExecuteNonQueryAsync();
        }

        var failed = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);
        var uncertain = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(1, failed.Failed);
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown, uncertain.State);
        Assert.Null((await repository.FindEventByIdAsync(local.Id))!.GoogleEventId);
        Assert.Single(api.EventsByCalendar["work"]);

        await using (var connection = new SqliteConnection($"Data Source={databasePath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "DROP TRIGGER fail_create_link;";
            await command.ExecuteNonQueryAsync();
        }

        var recovered = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);
        var confirmed = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        var stored = (await repository.FindEventByIdAsync(local.Id))!;
        Assert.Equal(0, recovered.Failed);
        Assert.Equal(SyncCreateOperationState.Confirmed, confirmed.State);
        Assert.Equal(confirmed.OperationId, stored.GoogleEventId);
        Assert.False(stored.IsDirty);
        Assert.Single(api.EventsByCalendar["work"]);
        Assert.Single(api.Operations, item => item.StartsWith("insert:work:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SyncAsync_RecoveryRemoteEditIsStoredAsSnapshotAndKeepsLocalDirty()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowAfterInsertCommit = true, ThrowOnGet = true };
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            Id = "remote-changed-during-recovery", CalendarId = "work", Title = "sent title",
            Description = "sent description",
            Start = new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        var first = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);
        var pending = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(1, first.Failed);
        api.ThrowOnGet = false;
        api.ThrowAfterInsertCommit = false;
        api.EventsByCalendar["work"][pending.OperationId].Summary = "edited remotely before recovery";

        var second = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        var held = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        var stored = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(local.Id));
        var snapshot = Assert.IsType<SyncEventSnapshot>(await repository.FindSyncEventSnapshotAsync(
            local.Id, held.AccountBindingId!, held.CalendarId!, held.RemoteEventId!));
        Assert.Equal(1, second.Failed);
        Assert.Equal(SyncCreateOperationState.Held, held.State);
        Assert.Contains("remote snapshot", held.Diagnostic, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(pending.PayloadJson, held.PayloadJson);
        Assert.True(stored.IsDirty);
        Assert.Equal("sent title", stored.Title);
        Assert.Equal(2, snapshot.SchemaVersion);
        Assert.Equal("edited remotely before recovery",
            System.Text.Json.JsonDocument.Parse(snapshot.FieldsJson).RootElement.GetProperty("Summary").GetString());
        Assert.Single(api.EventsByCalendar["work"]);
        Assert.Single(api.Operations, item => item.StartsWith("insert:work:", StringComparison.Ordinal));
    }

#if !CORE_RUNTIME_TESTS
    [Fact]
    public async Task DescriptionOnlyEdit_IsDirtyPreviewedAndPushedToGoogle()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        await repository.SaveSettingsAsync(settings);
        var original = new CalendarEvent
        {
            Id = "description-only",
            CalendarId = "work",
            GoogleEventId = "remote-description",
            LastSyncedGoogleEtag = "etag-description-before",
            LastSyncedAt = DateTimeOffset.Now.AddDays(-1),
            Title = "Existing event",
            Description = "before",
            Start = new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 6, 10, 10, 0, 0, TimeSpan.FromHours(9)),
            IsDirty = false,
            UpdatedAt = DateTimeOffset.Now.AddDays(-1)
        };
        await repository.UpsertSyncedEventAsync(original);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-description",
            ETag = "etag-description-before",
            Summary = original.Title,
            Description = original.Description,
            Start = new EventDateTime { DateTimeDateTimeOffset = original.Start },
            End = new EventDateTime { DateTimeDateTimeOffset = original.End },
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);
        var viewModel = Track(new MainViewModel(repository, service));
        await viewModel.InitializeAsync();
        var storedOriginal = await repository.FindEventByGoogleEventIdAsync("work", "remote-description");
        Assert.NotNull(storedOriginal);
        var previousUpdatedAt = storedOriginal.UpdatedAt;

        viewModel.SelectEvent(storedOriginal);
        viewModel.Description = "after";
        await viewModel.SaveCurrentEventAsync();

        var dirty = Assert.Single(await repository.LoadDirtyEventsAsync(), item => item.Id == original.Id);
        Assert.True(dirty.IsDirty);
        Assert.True(dirty.UpdatedAt > previousUpdatedAt);
        Assert.Equal("Description", dirty.DirtyFields);
        var preview = await service.PreviewAsync(settings);
        var previewItem = Assert.Single(preview.PushItems, item => item.LocalId == original.Id);
        Assert.Equal("Description", previewItem.ChangeFields);

        await service.SyncAsync(settings);

        Assert.Contains(api.Operations, item => item == "update:work:remote-description");
        Assert.Equal("after", api.EventsByCalendar["work"]["remote-description"].Description);
        Assert.DoesNotContain(await repository.LoadDirtyEventsAsync(), item => item.Id == original.Id);
    }
#endif

    [Fact]
    public async Task PreviewAsync_IncludesFieldDiffsForDirtyLocalUpdateAgainstGoogle()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "field-diff-local",
            CalendarId = "work",
            GoogleEventId = "remote-field-diff",
            Title = "Local title",
            Description = "Local description",
            Location = "Local room",
            Start = new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 6, 10, 10, 0, 0, TimeSpan.FromHours(9)),
            ReminderMinutesBeforeStart = 10,
            IsAppReminderEnabled = true,
            IsGoogleEmailReminderEnabled = false,
            GoogleReminderMetadata = new GoogleReminderMetadata
            {
                UseDefault = false,
                Source = "explicit",
                AdoptedReminderMinutes = 10,
                AdoptedReminderMethod = "popup",
                PopupMinutes = [10]
            },
            IsDirty = true,
            DirtyFields = "Title,Description,Location,Reminder"
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-field-diff",
            Summary = "Google title",
            Description = "Google description",
            Location = "Google room",
            Start = new EventDateTime { DateTimeDateTimeOffset = local.Start.AddHours(1) },
            End = new EventDateTime { DateTimeDateTimeOffset = local.End.AddHours(1) },
            Status = "confirmed",
            Reminders = new Event.RemindersData
            {
                UseDefault = false,
                Overrides = [new EventReminder { Method = "email", Minutes = 30 }]
            }
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var preview = await service.PreviewAsync(settings);

        var item = Assert.Single(preview.ConflictItems, entry => entry.LocalId == "field-diff-local");
        Assert.Contains(item.FieldDiffs!, diff => diff.FieldName == "Title" && diff.LocalValue == "Local title" && diff.GoogleValue == "Google title" && diff.IsDifferent);
        Assert.Contains(item.FieldDiffs!, diff => diff.FieldName == "Description" && diff.LocalValue == "Local description" && diff.GoogleValue == "Google description" && diff.IsDifferent);
        Assert.Contains(item.FieldDiffs!, diff => diff.FieldName == "Location" && diff.LocalValue == "Local room" && diff.GoogleValue == "Google room" && diff.IsDifferent);
        Assert.Contains(item.FieldDiffs!, diff => diff.FieldName == "Reminder" && diff.LocalValue.Contains("popup 10") && diff.GoogleValue.Contains("email 30") && diff.IsDifferent);
    }

    [Fact]
    public async Task PreviewAsync_IncludesFieldDiffsForRemoteDirtyConflict()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            Id = "conflict-local",
            CalendarId = "work",
            GoogleEventId = "remote-conflict",
            Title = "Local conflict",
            Description = "Local body",
            Start = new DateTimeOffset(2026, 6, 11, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 6, 11, 10, 0, 0, TimeSpan.FromHours(9)),
            IsDirty = true,
            DirtyFields = "Title"
        };
        await repository.SaveEventAsync(local);
        await repository.SaveSyncTokenAsync("work", "preview-conflict-token");
        api.UpsertRemote("work", new Event
        {
            Id = "remote-conflict",
            Summary = "Google conflict",
            Description = "Google body",
            Start = new EventDateTime { DateTimeDateTimeOffset = local.Start },
            End = new EventDateTime { DateTimeDateTimeOffset = local.End },
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var preview = await service.PreviewAsync(settings);

        var item = Assert.Single(preview.ConflictItems, entry => entry.LocalId == "conflict-local");
        Assert.Contains(nameof(SyncConflictPolicy.SkipLocalDirty), item.Detail);
        Assert.Contains(item.FieldDiffs!, diff => diff.FieldName == "Title" && diff.LocalValue == "Local conflict" && diff.GoogleValue == "Google conflict" && diff.IsDifferent);
    }

    [Fact]
    public async Task SyncAsync_PullsRemoteCreateUpdateAndDelete()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var service = new GoogleCalendarSyncService(repository, api);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-1",
            Summary = "remote create",
            Start = DateTimeEvent(2026, 1, 3, 9),
            End = DateTimeEvent(2026, 1, 3, 10),
            Status = "confirmed"
        });

        await service.SyncAsync(settings);
        var local = (await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero))).Single();
        Assert.Equal("remote create", local.Title);
        Assert.False(local.IsDirty);
        var initialSnapshot = await repository.FindSyncEventSnapshotAsync(
            local.Id, settings.GoogleCalendarSyncBinding!.BindingId, "work", "remote-1");
        Assert.Equal(2, initialSnapshot!.SchemaVersion);
        Assert.Equal(local.LastSyncedGoogleEtag, initialSnapshot.ETag);

        api.UpsertRemote("work", new Event
        {
            Id = "remote-1",
            ETag = "remote-etag-2",
            Summary = "remote update",
            Start = DateTimeEvent(2026, 1, 3, 9),
            End = DateTimeEvent(2026, 1, 3, 10),
            Status = "confirmed"
        });
        await service.SyncAsync(settings);
        local = (await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1))).Single();
        Assert.Equal("remote update", local.Title);
        var updatedSnapshot = await repository.FindSyncEventSnapshotAsync(
            local.Id, settings.GoogleCalendarSyncBinding.BindingId, "work", "remote-1");
        Assert.NotEqual(initialSnapshot.ETag, updatedSnapshot!.ETag);

        api.UpsertRemote("work", new Event
        {
            Id = "remote-1",
            Summary = "remote update",
            Start = DateTimeEvent(2026, 1, 3, 9),
            End = DateTimeEvent(2026, 1, 3, 10),
            Status = "cancelled"
        });
        await service.SyncAsync(settings);
        local = (await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1), includeDeleted: true)).Single();
        Assert.True(local.IsDeleted);
        Assert.False(local.IsDirty);
    }

    [Fact]
    public async Task SyncAsync_AndPreviewAsync_RetryExpiredTokenWithCompletePagedRemoteDelta()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { PageSize = 1 };
        var settings = CreateSettings("work");
        var service = new GoogleCalendarSyncService(repository, api);
        api.UpsertRemote("work", new Event { Id = "remote-first", Summary = "First remote event", Start = DateTimeEvent(2026, 8, 1, 9), End = DateTimeEvent(2026, 8, 1, 10), Status = "confirmed" });
        api.UpsertRemote("work", new Event { Id = "remote-second", Summary = "Second remote event", Start = DateTimeEvent(2026, 8, 2, 9), End = DateTimeEvent(2026, 8, 2, 10), Status = "confirmed" });
        await repository.SaveSyncTokenAsync("work", "stale-token");
        api.StaleSyncTokens.Add("stale-token");

        var preview = await service.PreviewAsync(settings);

        Assert.Equal(2, preview.PullItems.Count);
        Assert.Equal("stale-token", await repository.GetSyncTokenAsync("work"));
        Assert.Collection(api.ListRequests,
            request => Assert.Equal("stale-token", request.SyncToken),
            request => { Assert.Null(request.SyncToken); Assert.Null(request.PageToken); },
            request => { Assert.Null(request.SyncToken); Assert.Equal("1", request.PageToken); });

        api.ListRequests.Clear();
        api.StaleSyncTokens.Add("stale-token");
        var result = await service.SyncAsync(settings);

        Assert.Equal(2, result.Pulled);
        Assert.Equal("token-work-2", await repository.GetSyncTokenAsync("work"));
        Assert.Collection(api.ListRequests,
            request => Assert.Equal("stale-token", request.SyncToken),
            request => { Assert.Null(request.SyncToken); Assert.Null(request.PageToken); },
            request => { Assert.Null(request.SyncToken); Assert.Equal("1", request.PageToken); });
    }

    [Theory]
    [InlineData(SyncConflictPolicy.SkipLocalDirty, "Local change", true, 0, 1)]
    [InlineData(SyncConflictPolicy.PreferLocal, "Local change", false, 1, 0)]
    [InlineData(SyncConflictPolicy.PreferGoogle, "Google change", false, 0, 0)]
    public async Task SyncAsync_AndPreviewAsync_ExpiredTokenFullSnapshotUsesConflictPolicy(
        SyncConflictPolicy policy,
        string expectedTitle,
        bool expectedDirty,
        int expectedPushed,
        int expectedSkipped)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = policy;
        var local = new CalendarEvent
        {
            Id = "local-dirty",
            CalendarId = "work",
            GoogleEventId = "remote-matching",
            Title = "Local change",
            Start = DateTimeEvent(2026, 8, 3, 9).DateTimeDateTimeOffset!.Value,
            End = DateTimeEvent(2026, 8, 3, 10).DateTimeDateTimeOffset!.Value,
            IsDirty = true,
            DirtyFields = "Title"
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-matching",
            ETag = "reviewed-etag",
            Summary = "Google change",
            Start = DateTimeEvent(2026, 8, 3, 9),
            End = DateTimeEvent(2026, 8, 3, 10),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);
        await repository.SaveSyncTokenAsync("work", "stale-token");
        api.StaleSyncTokens.Add("stale-token");

        var preview = await service.PreviewAsync(settings);

        Assert.Contains(preview.ConflictItems, item => item.LocalId == local.Id);
        var approval = preview.CreateApproval();
        RearmPreviewEvents(preview, api);

        await repository.SaveSyncTokenAsync("work", "stale-token");
        api.StaleSyncTokens.Add("stale-token");
        var result = await service.SyncAsync(settings, refreshReminderMetadataAfterSync: false, previewApproval: approval);

        Assert.Equal(expectedPushed, result.Pushed);
        Assert.Equal(expectedSkipped, result.Skipped);
        Assert.Equal(expectedTitle, (await repository.FindEventByIdAsync(local.Id))!.Title);
        Assert.Equal(expectedDirty, (await repository.FindEventByIdAsync(local.Id))!.IsDirty);
    }

    [Theory]
    [InlineData(SyncConflictPolicy.SkipLocalDirty, "Local title", true, 1, "old-token")]
    [InlineData(SyncConflictPolicy.PreferLocal, "Local title", false, 0, "token-work-1")]
    [InlineData(SyncConflictPolicy.PreferGoogle, "Google title", false, 0, "token-work-1")]
    public async Task SyncAsync_ExecutesRemoteDeltaConflictPolicyBeforeDirtyPush(
        SyncConflictPolicy policy,
        string expectedLocalTitle,
        bool expectedDirty,
        int expectedConflicts,
        string expectedToken)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = policy;
        var local = new CalendarEvent
        {
            Id = "policy-local",
            CalendarId = "work",
            GoogleEventId = "policy-remote",
            Title = "Local title",
            Description = "Local description",
            Start = new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true,
            DirtyFields = "Title,Description"
        };
        await repository.SaveEventAsync(local);
        await repository.SaveSyncTokenAsync("work", "old-token");
        api.UpsertRemote("work", new Event
        {
            Id = "policy-remote",
            ETag = "policy-etag",
            Summary = "Google title",
            Description = "Google description",
            Start = DateTimeEvent(2026, 7, 1, 9),
            End = DateTimeEvent(2026, 7, 1, 10),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);
        var plannedPreview = await service.PreviewAsync(settings);
        Assert.Contains(plannedPreview.UntrustedConflictApprovals, item => item.LocalId == local.Id);
        RearmPreviewEvents(plannedPreview, api);
        var approval = plannedPreview.CreateApproval();

        var result = await service.SyncAsync(settings, refreshReminderMetadataAfterSync: false, previewApproval: approval);

        var stored = await repository.FindEventByIdAsync(local.Id);
        Assert.NotNull(stored);
        Assert.Equal(expectedLocalTitle, stored!.Title);
        Assert.Equal(expectedDirty, stored.IsDirty);
        Assert.Equal(expectedConflicts, result.Conflicts);
        Assert.Equal(expectedToken, await repository.GetSyncTokenAsync("work"));
        Assert.Equal("list:work", api.Operations[0]);
        Assert.Equal(policy == SyncConflictPolicy.PreferLocal, api.Operations.Contains("update:work:policy-remote"));
        Assert.Equal(policy == SyncConflictPolicy.PreferLocal ? "Local title" : "Google title", api.EventsByCalendar["work"]["policy-remote"].Summary);
    }

    [Fact]
    public async Task SyncAsync_PreferLocalUsesPlannedRemoteEventAndPreservesRemoteOwnedFields()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnGet = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "prefer-local-planned",
            CalendarId = "work",
            GoogleEventId = "prefer-local-remote",
            Title = "Local title",
            Start = new DateTimeOffset(2026, 7, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 7, 2, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        await repository.SaveSyncTokenAsync("work", "old-token");
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            ETag = "planned-etag",
            Summary = "Google title",
            Start = DateTimeEvent(2026, 7, 2, 9),
            End = DateTimeEvent(2026, 7, 2, 10),
            Status = "confirmed",
            Attendees = [new EventAttendee { Email = "guest@example.test" }]
        });
        var service = new GoogleCalendarSyncService(repository, api);
        var plannedPreview = await service.PreviewAsync(settings);
        Assert.Contains(plannedPreview.UntrustedConflictApprovals, item => item.LocalId == local.Id);
        RearmPreviewEvents(plannedPreview, api);
        var approval = plannedPreview.CreateApproval();

        var result = await service.SyncAsync(settings, refreshReminderMetadataAfterSync: false, previewApproval: approval);

        Assert.True(result.Failed == 0, string.Join(" | ", api.Operations));
        var remote = api.EventsByCalendar["work"][local.GoogleEventId];
        Assert.Equal("Local title", remote.Summary);
        Assert.Contains(remote.Attendees!, attendee => attendee.Email == "guest@example.test");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncAsync_ThreeWayMergePreservesIndependentTextEditsAndCommitsRemoteSnapshot(bool reedit)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            Id = "merge-local", CalendarId = "work", GoogleEventId = "merge-remote",
            LastSyncedGoogleEtag = "base-etag", Title = "Base title", Location = "Base room",
            Description = "Base description", Start = new DateTimeOffset(2026, 9, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 9, 1, 10, 0, 0, TimeSpan.Zero), IsDirty = false
        };
        await repository.UpsertSyncedEventAsync(local);
        var baseline = new Event
        {
            Id = local.GoogleEventId, ETag = "base-etag", Summary = "Base title", Location = "Base room",
            Description = "Base description", Start = DateTimeEvent(2026, 9, 1, 9),
            End = DateTimeEvent(2026, 9, 1, 10), Status = "confirmed"
        };
        await repository.SaveSyncEventSnapshotAsync(new SyncEventSnapshot(local.Id,
            settings.GoogleCalendarSyncBinding!.BindingId, "work", local.GoogleEventId!, "base-etag", 2,
            System.Text.Json.JsonSerializer.Serialize(baseline), DateTimeOffset.UtcNow.UtcTicks));

        var edited = await repository.FindEventByIdAsync(local.Id);
        edited!.Title = "Local title";
        edited.IsDirty = true;
        edited.DirtyFields = "Title";
        await repository.SaveEventAsync(edited);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId, ETag = "remote-etag", Summary = "Base title", Location = "Google room",
            Description = "Base description", Start = DateTimeEvent(2026, 9, 1, 9),
            End = DateTimeEvent(2026, 9, 1, 10), Status = "confirmed",
            Attendees = [new EventAttendee { Email = "guest@example.test" }]
        });

        var service = new GoogleCalendarSyncService(repository, api);
        var preview = await service.PreviewAsync(settings);
        Assert.Single(preview.PushItems, item => item.LocalId == local.Id);
        Assert.Empty(preview.ConflictItems);
        Assert.DoesNotContain(api.Operations, operation => operation.StartsWith("update:", StringComparison.Ordinal));
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);

        if (reedit)
        {
            api.AfterRemoteUpdate = async () =>
            {
                var newer = (await repository.FindEventByIdAsync(local.Id))!;
                newer.Title = "Revised title";
                await repository.SaveEventAsync(newer);
            };
        }
        var result = await service.SyncAsync(settings);
        Assert.Equal(0, result.Failed);

        var remote = api.EventsByCalendar["work"][local.GoogleEventId!];
        var stored = await repository.FindEventByIdAsync(local.Id);
        var snapshot = await repository.FindSyncEventSnapshotAsync(local.Id,
            settings.GoogleCalendarSyncBinding.BindingId, "work", local.GoogleEventId!);
        Assert.Equal(1, result.Pushed);
        Assert.Equal("Local title", remote.Summary);
        Assert.Equal("Google room", remote.Location);
        Assert.Contains(remote.Attendees!, attendee => attendee.Email == "guest@example.test");
        Assert.Equal(reedit ? "Revised title" : "Local title", stored!.Title);
        Assert.Equal("Google room", stored.Location);
        Assert.Equal(reedit, stored.IsDirty);
        Assert.Equal(remote.ETag, stored.LastSyncedGoogleEtag);
        Assert.Equal(2, snapshot!.SchemaVersion);
        Assert.Equal(remote.ETag, snapshot.ETag);
        Assert.Contains("Google room", snapshot.FieldsJson);
        if (reedit)
        {
            api.AfterRemoteUpdate = null;
            var next = await service.SyncAsync(settings);
            Assert.Equal(0, next.Failed);
            Assert.Equal("Revised title", api.EventsByCalendar["work"][local.GoogleEventId!].Summary);
            Assert.Equal("Google room", api.EventsByCalendar["work"][local.GoogleEventId!].Location);
            Assert.False((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
        }
    }

    [Fact]
    public async Task SyncAsync_ThreeWayMergeRechecksLocalRevisionImmediatelyBeforeConditionalUpdate()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            Id = "merge-race-local", CalendarId = "work", GoogleEventId = "merge-race-remote",
            LastSyncedGoogleEtag = "merge-race-base", Title = "Base title", Location = "Base room",
            Description = "Base description", Start = new DateTimeOffset(2026, 9, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 9, 1, 10, 0, 0, TimeSpan.Zero), IsDirty = false
        };
        await repository.UpsertSyncedEventAsync(local);
        var baseline = new Event
        {
            Id = local.GoogleEventId, ETag = "merge-race-base", Summary = "Base title", Location = "Base room",
            Description = "Base description", Start = DateTimeEvent(2026, 9, 1, 9),
            End = DateTimeEvent(2026, 9, 1, 10), Status = "confirmed"
        };
        await repository.SaveSyncEventSnapshotAsync(new SyncEventSnapshot(local.Id,
            settings.GoogleCalendarSyncBinding!.BindingId, "work", local.GoogleEventId!, "merge-race-base", 2,
            System.Text.Json.JsonSerializer.Serialize(baseline), DateTimeOffset.UtcNow.UtcTicks));
        var edited = await repository.FindEventByIdAsync(local.Id);
        edited!.Title = "Planned local title";
        edited.IsDirty = true;
        edited.DirtyFields = "Title";
        await repository.SaveEventAsync(edited);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId, ETag = "merge-race-remote-etag", Summary = "Base title", Location = "Google room",
            Description = "Base description", Start = DateTimeEvent(2026, 9, 1, 9),
            End = DateTimeEvent(2026, 9, 1, 10), Status = "confirmed"
        });

        var proxy = DispatchProxy.Create<ICalendarSyncRepository, MutatingSyncRepositoryProxy>();
        var proxyState = (MutatingSyncRepositoryProxy)proxy;
        proxyState.Inner = repository;
        proxyState.MutateLocalEventId = local.Id;
        var result = await new FavGCalSchedulerClone.App.Services.GoogleCalendarSyncEngine(proxy, api).SyncAsync(settings);

        Assert.Equal(0, result.Failed);
        Assert.Equal(1, result.Skipped);
        Assert.DoesNotContain(api.Operations, operation => operation.StartsWith("update:", StringComparison.Ordinal));
        var stored = await repository.FindEventByIdAsync(local.Id);
        Assert.Equal("Latest concurrent title", stored!.Title);
        Assert.True(stored.IsDirty);
        Assert.Equal("Base title", api.EventsByCalendar["work"][local.GoogleEventId!].Summary);
        Assert.Null(await repository.GetSyncTokenAsync("work"));
    }

    [Fact]
    public async Task SyncAsync_RecurrenceSplitCreatesFutureMasterAndMovesExceptionBeforeShorteningSource()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var splitStart = new DateTimeOffset(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);
        var future = new CalendarEvent
        {
            Id = "split-future-master", CalendarId = "work", Title = "Series",
            Start = splitStart, End = splitStart.AddHours(1), RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]",
            IsDirty = true
        };
        await repository.SaveNewEventWithCreateOperationAsync(future,
            SyncCreateOperation.CreatePending(future,
                System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(future))));
        var futureOperation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(future.Id));
        var source = new CalendarEvent
        {
            Id = "split-source-master", CalendarId = "work", GoogleEventId = "split-source-remote",
            LastSyncedGoogleEtag = "source-before", Title = "Series",
            Start = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=1\"]", IsDirty = true, DirtyFields = "Recurrence"
        };
        await repository.SaveEventAsync(source);
        var movedException = new CalendarEvent
        {
            Id = "split-moved-exception", CalendarId = "work", Title = "Moved exception",
            Description = "Exception body", Start = splitStart.AddHours(1), End = splitStart.AddHours(2),
            OriginalStart = splitStart, RecurringParentId = future.Id, IsRecurrenceException = true,
            IsDirty = true, DirtyFields = "Title,Description"
        };
        await repository.SaveEventAsync(movedException);
        api.UpsertRemote("work", new Event
        {
            Id = "split-source-remote", ETag = "source-before", Summary = "Series",
            Start = DateTimeEvent(2026, 10, 1, 9), End = DateTimeEvent(2026, 10, 1, 10),
            Recurrence = ["RRULE:FREQ=DAILY;COUNT=4"], Status = "confirmed"
        });
        api.UpsertRemote("work", new Event
        {
            Id = "future-instance", ETag = "instance-before", Summary = "Series",
            RecurringEventId = futureOperation.OperationId,
            OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = splitStart },
            Start = DateTimeEvent(2026, 10, 3, 9), End = DateTimeEvent(2026, 10, 3, 10), Status = "confirmed"
        });
        api.ExcludedListEventIds.Add("future-instance");

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal(0, result.Failed);
        Assert.Single(api.Operations, operation => operation == $"insert:work:{futureOperation.OperationId}");
        Assert.Single(api.Operations, operation => operation == "update:work:future-instance");
        Assert.Single(api.Operations, operation => operation == "update:work:split-source-remote");
        Assert.True(api.Operations.IndexOf($"insert:work:{futureOperation.OperationId}")
            < api.Operations.IndexOf("update:work:future-instance"));
        Assert.True(api.Operations.IndexOf("update:work:future-instance")
            < api.Operations.IndexOf("update:work:split-source-remote"));
        Assert.DoesNotContain(api.Operations, operation => operation.StartsWith("insert:work:", StringComparison.Ordinal)
            && !operation.EndsWith(futureOperation.OperationId, StringComparison.Ordinal));
        Assert.False((await repository.FindEventByIdAsync(movedException.Id))!.IsDirty);
    }

    [Fact]
    public async Task SyncAsync_RecurrenceSplitSourceUpdateFailureCanRetryWithoutDuplicateCreates()
    {
        var databasePath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(databasePath);
        await repository.InitializeAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var splitStart = new DateTimeOffset(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);
        var future = new CalendarEvent
        {
            Id = "split-future-fault", CalendarId = "work", Title = "Series",
            Start = splitStart, End = splitStart.AddHours(1), RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]",
            IsDirty = true
        };
        await repository.SaveNewEventWithCreateOperationAsync(future,
            SyncCreateOperation.CreatePending(future,
                System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(future))));
        var source = new CalendarEvent
        {
            Id = "split-source-fault", CalendarId = "work", GoogleEventId = "split-source-fault-remote",
            LastSyncedGoogleEtag = "source-before", Title = "Series",
            Start = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]", IsDirty = true, DirtyFields = "Recurrence"
        };
        await repository.SaveEventAsync(source);
        var movedException = new CalendarEvent
        {
            Id = "split-exception-fault", CalendarId = "work", Title = "Moved exception",
            Description = "Exception body", Start = splitStart.AddHours(1), End = splitStart.AddHours(2),
            OriginalStart = splitStart, RecurringParentId = future.Id, IsRecurrenceException = true,
            IsDirty = true, DirtyFields = "Title,Description"
        };
        await repository.SaveEventAsync(movedException);
        api.UpsertRemote("work", new Event
        {
            Id = source.GoogleEventId, ETag = "source-before", Summary = "Series",
            Start = DateTimeEvent(2026, 10, 1, 9), End = DateTimeEvent(2026, 10, 1, 10),
            Recurrence = ["RRULE:FREQ=DAILY;COUNT=4"], Status = "confirmed"
        });
        api.UpsertRemote("work", new Event
        {
            Id = "future-instance-fault", ETag = "instance-before", Summary = "Series",
            RecurringEventId = (await repository.LoadSyncCreateOperationsAsync(future.Id)).Single().OperationId,
            OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = splitStart },
            Start = DateTimeEvent(2026, 10, 3, 9), End = DateTimeEvent(2026, 10, 3, 10), Status = "confirmed"
        });
        api.ExcludedListEventIds.Add("future-instance-fault");
        api.FailedConditionalUpdateEventIds.Add(source.GoogleEventId!);
        var futureOperationId = (await repository.LoadSyncCreateOperationsAsync(future.Id)).Single().OperationId;

        var first = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.True(first.Failed > 0);
        Assert.Equal("RRULE:FREQ=DAILY;COUNT=4", Assert.Single(api.EventsByCalendar["work"][source.GoogleEventId!].Recurrence!));
        Assert.Single(api.Operations, item => item == $"insert:work:{futureOperationId}");
        Assert.Single(api.Operations, item => item == "update:work:future-instance-fault");
        Assert.DoesNotContain(api.Operations, item => item == $"update:work:{source.GoogleEventId}");
        Assert.Equal(
            new[] { ("work", "future-instance-fault", "instance-before"), ("work", source.GoogleEventId!, "source-before") },
            api.ConditionalUpdateAttempts);
        Assert.True((await repository.FindEventByIdAsync(source.Id))!.IsDirty);
        Assert.False((await repository.FindEventByIdAsync(movedException.Id))!.IsDirty);
        Assert.Null(await repository.GetSyncTokenAsync("work"));

        api.FailedConditionalUpdateEventIds.Clear();
        var reopenedRepository = new CalendarRepository(databasePath);
        await reopenedRepository.InitializeAsync();
        Assert.True((await reopenedRepository.FindEventByIdAsync(source.Id))!.IsDirty);
        Assert.False((await reopenedRepository.FindEventByIdAsync(movedException.Id))!.IsDirty);
        Assert.Null(await reopenedRepository.GetSyncTokenAsync("work"));
        var second = await new GoogleCalendarSyncService(reopenedRepository, api).SyncAsync(settings);

        Assert.Equal(0, second.Failed);
        Assert.Single(api.Operations, item => item == $"insert:work:{futureOperationId}");
        Assert.Single(api.Operations, item => item == "update:work:future-instance-fault");
        Assert.Single(api.Operations, item => item == $"update:work:{source.GoogleEventId}");
        Assert.Equal(
            new[]
            {
                ("work", "future-instance-fault", "instance-before"),
                ("work", source.GoogleEventId!, "source-before"),
                ("work", source.GoogleEventId!, "source-before")
            },
            api.ConditionalUpdateAttempts);
        Assert.Equal("RRULE:FREQ=DAILY;COUNT=2", Assert.Single(api.EventsByCalendar["work"][source.GoogleEventId!].Recurrence!));
        Assert.False((await reopenedRepository.FindEventByIdAsync(source.Id))!.IsDirty);
        Assert.NotNull(await reopenedRepository.GetSyncTokenAsync("work"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncAsync_ReeditDuringUpdate_PreservesNewerEditAndResyncs(bool todo)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var prefix = todo ? "#todoA0% " : "";
        var local = CreateEventForStableCreate("reedit", prefix + "first");
        local.IsTodoLike = todo;
        local.GoogleEventId = "remote";
        local.LastSyncedGoogleEtag = "before";
        local.IsDirty = true;
        local.DirtyFields = "Title";
        await repository.SaveEventAsync(local);
        var remote = GoogleEventMapper.ToGoogleEvent(local);
        remote.Id = "remote";
        remote.ETag = "before";
        remote.Status = "confirmed";
        remote.Summary = prefix + "original";
        api.UpsertRemote("work", remote);
        api.AfterRemoteUpdate = async () =>
        {
            var newer = (await repository.FindEventByIdAsync(local.Id))!;
            newer.Title = prefix + "second";
            newer.IsDirty = true;
            newer.DirtyFields = "Title";
            await repository.SaveEventAsync(newer);
        };

        var service = new GoogleCalendarSyncService(repository, api);
        var first = await service.SyncAsync(settings);
        var pending = (await repository.FindEventByIdAsync(local.Id))!;
        Assert.Equal(prefix + "second", pending.Title);
        Assert.True(pending.IsDirty);
        Assert.Equal(0, first.Failed);
        var sent = api.EventsByCalendar["work"]["remote"];
        Assert.Equal(prefix + "first", sent.Summary);
        Assert.Equal(sent.ETag, pending.LastSyncedGoogleEtag);
        var snapshot = await repository.FindSyncEventSnapshotAsync(local.Id,
            settings.GoogleCalendarSyncBinding!.BindingId, "work", "remote");
        Assert.Equal(sent.ETag, snapshot!.ETag);
        api.AfterRemoteUpdate = null;
        var second = await service.SyncAsync(settings);
        Assert.Equal(0, second.Failed);
        Assert.Equal(0, second.Conflicts);
        Assert.Equal(prefix + "second", api.EventsByCalendar["work"]["remote"].Summary);
        Assert.False((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
        Assert.Equal(2, api.ConditionalUpdateAttempts.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncAsync_EditDuringStableCreatePreservesLatestLocalRevision(bool moveToAnotherCalendar)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi
        {
            InsertStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ContinueInsert = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var settings = CreateSettings("work", "other");
        var local = CreateEventForStableCreate("edit-during-create", "sent title");
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));

        var syncing = new GoogleCalendarSyncService(repository, api).SyncAsync(settings);
        await api.InsertStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var concurrentlyEdited = (await repository.FindEventByIdAsync(local.Id))!;
        concurrentlyEdited.Title = "latest local title";
        concurrentlyEdited.CalendarId = moveToAnotherCalendar ? "other" : "work";
        concurrentlyEdited.IsDirty = true;
        concurrentlyEdited.DirtyFields = "Title";
        await repository.SaveEventAsync(concurrentlyEdited);
        api.ContinueInsert.TrySetResult();
        var first = await syncing;

        var stored = (await repository.FindEventByIdAsync(local.Id))!;
        var operation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.True(stored.IsDirty);
        Assert.Equal("latest local title", stored.Title);
        Assert.Equal(moveToAnotherCalendar ? "other" : "work", stored.CalendarId);
        Assert.Equal(moveToAnotherCalendar ? SyncCreateOperationState.OutcomeUnknown : SyncCreateOperationState.Confirmed, operation.State);
        Assert.Single(api.Operations, item => item.StartsWith("insert:work:", StringComparison.Ordinal));
        Assert.Equal(1, api.InsertAttempts);

        if (moveToAnotherCalendar)
        {
            Assert.Null(stored.GoogleEventId);
            Assert.True(first.Failed > 0);
            Assert.Single(api.EventsByCalendar["work"]);
            var retry = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);
            Assert.True(retry.Failed > 0);
            Assert.Equal(SyncCreateOperationState.OutcomeUnknown,
                Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id)).State);
            Assert.Single(api.EventsByCalendar["work"]);
            Assert.Equal(1, api.InsertAttempts);
        }
        else
        {
            Assert.Equal(operation.OperationId, stored.GoogleEventId);
            Assert.Equal(1, first.Pushed);
        }
    }

    [Fact]
    public async Task SyncAsync_DeleteDuringStableCreateRetainsTombstoneUntilConditionalDelete()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi
        {
            InsertStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ContinueInsert = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var settings = CreateSettings("work");
        var local = CreateEventForStableCreate("delete-during-create", "delete after send");
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));

        var syncing = new GoogleCalendarSyncService(repository, api).SyncAsync(settings);
        await api.InsertStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var deleted = (await repository.FindEventByIdAsync(local.Id))!;
        deleted.IsDeleted = true;
        deleted.IsDirty = true;
        await repository.SaveEventAsync(deleted);
        api.ContinueInsert.TrySetResult();
        var first = await syncing;

        var afterCreate = (await repository.FindEventByIdAsync(local.Id))!;
        var operation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(1, first.Pushed);
        Assert.True(afterCreate.IsDeleted);
        Assert.True(afterCreate.IsDirty);
        Assert.Equal(operation.OperationId, afterCreate.GoogleEventId);
        Assert.Equal(SyncCreateOperationState.Confirmed, operation.State);

        var second = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);
        Assert.Equal(1, second.Deleted);
        Assert.True(afterCreate.IsDeleted);
        Assert.False((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
        Assert.Empty(api.EventsByCalendar["work"]);
        Assert.Single(api.Operations, item => item.StartsWith("insert:work:", StringComparison.Ordinal));
        Assert.Single(api.Operations, item => item.StartsWith("delete-if-match:work:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SyncAsync_CancelDuringStableCreateLeavesUnknownIntentAndNeverPostsAgain()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi
        {
            InsertStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ContinueInsert = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var settings = CreateSettings("work");
        var local = CreateEventForStableCreate("cancel-during-create", "cancel send");
        await repository.SaveNewEventWithCreateOperationAsync(local,
            SyncCreateOperation.CreatePending(local, System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(local))));
        using var cancellation = new CancellationTokenSource();

        var syncing = new GoogleCalendarSyncService(repository, api).SyncAsync(
            settings, refreshReminderMetadataAfterSync: false, cancellation.Token);
        await api.InsertStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => syncing);

        var uncertain = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown, uncertain.State);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
        Assert.Empty(api.EventsByCalendar["work"]);
        Assert.Equal(1, api.InsertAttempts);

        var retried = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);
        Assert.True(retried.Failed > 0);
        Assert.Equal(SyncCreateOperationState.OutcomeUnknown,
            Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id)).State);
        Assert.Empty(api.EventsByCalendar["work"]);
        Assert.Equal(1, api.InsertAttempts);
    }

    [Theory]
    [InlineData(SyncConflictPolicy.SkipLocalDirty, "Local title", true, 0)]
    [InlineData(SyncConflictPolicy.PreferLocal, "Local title", false, 1)]
    [InlineData(SyncConflictPolicy.PreferGoogle, "Google title", false, 1)]
    public async Task SyncAsync_ThreeWayTextMergeAppliesPolicyOnlyToTrueTextConflict(
        SyncConflictPolicy policy, string expectedTitle, bool expectedDirty, int expectedUpdates)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = policy;
        var local = new CalendarEvent
        {
            Id = "merge-policy-local", CalendarId = "work", GoogleEventId = "merge-policy-remote",
            LastSyncedGoogleEtag = "policy-base-etag", Title = "Base title", Location = "Base room",
            Description = "Base description", Start = new DateTimeOffset(2026, 9, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 9, 2, 10, 0, 0, TimeSpan.Zero), IsDirty = false
        };
        await repository.UpsertSyncedEventAsync(local);
        var baseline = new Event
        {
            Id = local.GoogleEventId, ETag = "policy-base-etag", Summary = "Base title", Location = "Base room",
            Description = "Base description", Start = DateTimeEvent(2026, 9, 2, 9),
            End = DateTimeEvent(2026, 9, 2, 10), Status = "confirmed"
        };
        await repository.SaveSyncEventSnapshotAsync(new SyncEventSnapshot(local.Id,
            settings.GoogleCalendarSyncBinding!.BindingId, "work", local.GoogleEventId!, "policy-base-etag", 2,
            System.Text.Json.JsonSerializer.Serialize(baseline), DateTimeOffset.UtcNow.UtcTicks));
        var edited = await repository.FindEventByIdAsync(local.Id);
        edited!.Title = "Local title";
        edited.IsDirty = true;
        edited.DirtyFields = "Title";
        await repository.SaveEventAsync(edited);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId, ETag = "policy-remote-etag", Summary = "Google title", Location = "Base room",
            Description = "Base description", Start = DateTimeEvent(2026, 9, 2, 9),
            End = DateTimeEvent(2026, 9, 2, 10), Status = "confirmed"
        });

        var service = new GoogleCalendarSyncService(repository, api);
        var preview = await service.PreviewAsync(settings);
        if (policy == SyncConflictPolicy.SkipLocalDirty)
        {
            Assert.Single(preview.ConflictItems, item => item.LocalId == local.Id);
            Assert.Empty(preview.PushItems);
        }
        else
        {
            Assert.Single(preview.PushItems, item => item.LocalId == local.Id);
            Assert.Empty(preview.ConflictItems);
        }
        Assert.DoesNotContain(api.Operations, operation => operation.StartsWith("update:", StringComparison.Ordinal));

        var result = await service.SyncAsync(settings);

        var stored = await repository.FindEventByIdAsync(local.Id);
        Assert.Equal(expectedTitle, stored!.Title);
        Assert.Equal(expectedDirty, stored.IsDirty);
        Assert.Equal(expectedUpdates, api.Operations.Count(operation => operation == $"update:work:{local.GoogleEventId}"));
        if (policy == SyncConflictPolicy.SkipLocalDirty)
        {
            Assert.Equal(1, result.Conflicts);
        }
    }

    [Fact]
    public async Task SyncAsync_UnsupportedRemoteTimeChangeIsHeldInsteadOfPreferLocalWholeEventOverwrite()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "unsupported-time-local", CalendarId = "work", GoogleEventId = "unsupported-time-remote",
            LastSyncedGoogleEtag = "unsupported-time-base", Title = "Base title", Location = "Room",
            Description = "Details", Start = new DateTimeOffset(2026, 9, 3, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 9, 3, 10, 0, 0, TimeSpan.Zero), IsDirty = false
        };
        await repository.UpsertSyncedEventAsync(local);
        var baseline = new Event
        {
            Id = local.GoogleEventId, ETag = "unsupported-time-base", Summary = "Base title", Location = "Room",
            Description = "Details", Start = DateTimeEvent(2026, 9, 3, 9),
            End = DateTimeEvent(2026, 9, 3, 10), Status = "confirmed"
        };
        await repository.SaveSyncEventSnapshotAsync(new SyncEventSnapshot(local.Id,
            settings.GoogleCalendarSyncBinding!.BindingId, "work", local.GoogleEventId!, "unsupported-time-base", 2,
            System.Text.Json.JsonSerializer.Serialize(baseline), DateTimeOffset.UtcNow.UtcTicks));
        var edited = await repository.FindEventByIdAsync(local.Id);
        edited!.Title = "Local title";
        edited.IsDirty = true;
        edited.DirtyFields = "Title";
        await repository.SaveEventAsync(edited);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId, ETag = "unsupported-time-remote-etag", Summary = "Base title", Location = "Room",
            Description = "Details", Start = DateTimeEvent(2026, 9, 4, 9),
            End = DateTimeEvent(2026, 9, 4, 10), Status = "confirmed"
        });

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);
        var remote = api.EventsByCalendar["work"][local.GoogleEventId!];
        var stored = await repository.FindEventByIdAsync(local.Id);

        Assert.Equal(0, result.Failed);
        Assert.Equal(1, result.Skipped);
        Assert.DoesNotContain(api.Operations, operation => operation.StartsWith("update:", StringComparison.Ordinal));
        Assert.Equal(4, remote.Start.DateTimeDateTimeOffset!.Value.Day);
        Assert.Equal("Local title", stored!.Title);
        Assert.True(stored.IsDirty);
        Assert.Null(await repository.GetSyncTokenAsync("work"));
    }

    [Theory]
    [InlineData("other-etag", "Room", false)]
    [InlineData("other-etag", "Room", true)]
    [InlineData("before", "Concurrent room", true)]
    public async Task Repository_ReeditRejectsChangedEtagOrOverlappingText(string etag, string location, bool reedit)
    {
        var repository = await CreateRepositoryAsync();
        var sent = CreateEventForStableCreate("reedit-guard", "first");
        sent.GoogleEventId = "remote";
        sent.LastSyncedGoogleEtag = etag;
        sent.Location = "Room";
        sent.IsDirty = true;
        await repository.SaveEventAsync(sent);
        sent = (await repository.FindEventByIdAsync(sent.Id))!;
        var newer = (await repository.FindEventByIdAsync(sent.Id))!;
        if (reedit)
        {
            newer.Title = "second";
            newer.Location = location;
            await repository.SaveEventAsync(newer);
        }
        sent.LastSyncedGoogleEtag = "before";

        Assert.False(await repository.TryCommitMergedTextEventAsync(
            sent.Id, "account", "work", "remote", sent.UpdatedAt.UtcTicks, "after", "{}",
            "first", "Google room", null, "first", "Google room", null, true, sent));
        var stored = (await repository.FindEventByIdAsync(sent.Id))!;
        Assert.True(stored.IsDirty);
        Assert.Equal(reedit ? "second" : "first", stored.Title);
        Assert.Equal(location, stored.Location);
        Assert.Equal(etag, stored.LastSyncedGoogleEtag);
        Assert.Null(await repository.FindSyncEventSnapshotAsync(sent.Id, "account", "work", "remote"));
    }

    [Fact]
    public async Task Repository_TextMergeSnapshotFailureRollsBackLocalCleanState()
    {
        var repository = await CreateRepositoryAsync();
        var local = new CalendarEvent
        {
            Id = "merge-rollback-local", CalendarId = "work", GoogleEventId = "merge-rollback-remote",
            LastSyncedGoogleEtag = "before-etag", Title = "Local", Start = new DateTimeOffset(2026, 9, 3, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 9, 3, 10, 0, 0, TimeSpan.Zero), IsDirty = true, DirtyFields = "Title"
        };
        await repository.SaveEventAsync(local);
        var settings = CreateSettings("work");
        var persistedLocal = await repository.FindEventByIdAsync(local.Id);
        await repository.SaveSyncEventSnapshotAsync(new SyncEventSnapshot(local.Id,
            settings.GoogleCalendarSyncBinding!.BindingId, "work", local.GoogleEventId!, "before-etag", 2,
            "{\"Id\":\"merge-rollback-remote\",\"ETag\":\"before-etag\"}", DateTimeOffset.UtcNow.UtcTicks));
        await using (var connection = new SqliteConnection($"Data Source={repository.DatabasePath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TRIGGER fail_merge_snapshot BEFORE INSERT ON sync_event_snapshots
                BEGIN SELECT RAISE(ABORT, 'synthetic snapshot failure'); END;
                """;
            await command.ExecuteNonQueryAsync();
        }

        await Assert.ThrowsAsync<SqliteException>(() => repository.TryCommitMergedTextEventAsync(
            local.Id, settings.GoogleCalendarSyncBinding.BindingId, "work", local.GoogleEventId!, persistedLocal!.UpdatedAt.UtcTicks,
            "after-etag", "{\"Id\":\"merge-rollback-remote\",\"ETag\":\"after-etag\"}",
            "Local", null, null, "Local", null, null, clearDirty: true));

        var stored = await repository.FindEventByIdAsync(local.Id);
        var snapshot = await repository.FindSyncEventSnapshotAsync(local.Id,
            settings.GoogleCalendarSyncBinding.BindingId, "work", local.GoogleEventId!);
        Assert.True(stored!.IsDirty);
        Assert.Equal("before-etag", stored.LastSyncedGoogleEtag);
        Assert.Equal("before-etag", snapshot!.ETag);
    }

    [Fact]
    public async Task PreviewAsync_PreferLocalConflictUsesPlannedRemoteSnapshotForFieldDiffs()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnGet = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "prefer-local-preview",
            CalendarId = "work",
            GoogleEventId = "prefer-local-preview-remote",
            Title = "Local title",
            Start = new DateTimeOffset(2026, 7, 3, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 7, 3, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        await repository.SaveSyncTokenAsync("work", "old-token");
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            ETag = "failed-plan-etag",
            Summary = "Google title",
            Start = DateTimeEvent(2026, 7, 3, 9),
            End = DateTimeEvent(2026, 7, 3, 10),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var preview = await service.PreviewAsync(settings);

        var conflict = Assert.Single(preview.ConflictItems, item => item.LocalId == local.Id);
        Assert.NotNull(conflict.FieldDiffs);
        var titleDiff = Assert.Single(conflict.FieldDiffs!, diff => diff.FieldName == "Title");
        Assert.True(titleDiff.IsDifferent);
        Assert.Equal("Local title", titleDiff.LocalValue);
        Assert.Equal("Google title", titleDiff.GoogleValue);
        Assert.DoesNotContain(preview.PullItems, item => item.GoogleEventId == local.GoogleEventId);
    }

    [Fact]
    public async Task SyncAsync_FailedPlannedItemRetainsPriorSyncToken()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnUpdate = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "failed-planned-item",
            CalendarId = "work",
            GoogleEventId = "failed-planned-remote",
            Title = "Local title",
            Start = new DateTimeOffset(2026, 7, 4, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 7, 4, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        await repository.SaveSyncTokenAsync("work", "old-token");
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            ETag = "failed-planned-etag",
            Summary = "Google title",
            Start = DateTimeEvent(2026, 7, 4, 9),
            End = DateTimeEvent(2026, 7, 4, 10),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var approval = await ConfirmPreviewAsync(service, settings, api);
        var result = await service.SyncAsync(settings, refreshReminderMetadataAfterSync: false, previewApproval: approval);

        Assert.Equal(1, result.Failed);
        Assert.Equal("old-token", await repository.GetSyncTokenAsync("work"));
    }

    [Fact]
    public async Task SyncAsync_KeepsDirtyLocalChangesWhenPushOrPullFails()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnInsert = true };
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "unsynced",
            Start = new DateTimeOffset(2026, 1, 4, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 4, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(local);
        var service = new GoogleCalendarSyncService(repository, api);

        var result = await service.SyncAsync(settings);
        var stored = (await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1))).Single();
        Assert.Equal(1, result.Failed);
        Assert.True(stored.IsDirty);
        Assert.Null(stored.GoogleEventId);

        await repository.MarkSyncedAsync(stored);
        api.ThrowOnInsert = false;
        await repository.SaveSyncTokenAsync("work", null);
        api.ThrowOnList = true;
        result = await service.SyncAsync(settings);
        var diagnostics = await service.LoadDiagnosticsAsync(settings);
        Assert.Equal(1, result.Failed);
        var pullFailure = Assert.Single(diagnostics.Failures, item => item.Direction == "Pull");
        Assert.Equal("work", pullFailure.CalendarId);
        Assert.False(pullFailure.SyncTokenPresent);
        Assert.Equal("UnknownRemoteFailure", pullFailure.FailureCategory);
        Assert.Contains("同期に失敗しました", pullFailure.FailureReason);
        Assert.Null(pullFailure.ExceptionMessage);
        Assert.Null(await repository.GetSyncTokenAsync("work"));
    }

    [Fact]
    public async Task SyncAsync_RecordsFailedDirtyEventDiagnostics()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnInsert = true };
        var settings = CreateSettings("work");
        settings.EnableSyncDiagnostics = true;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "diagnostic target",
            Start = new DateTimeOffset(2026, 1, 4, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 4, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(local);
        var service = new GoogleCalendarSyncService(repository, api);

        var result = await service.SyncAsync(settings);
        var diagnostics = await service.LoadDiagnosticsAsync(settings);

        Assert.Equal(1, result.Failed);
        var failure = Assert.Single(diagnostics.Failures);
        Assert.Equal("(予定内容は診断に記録しません)", failure.Title);
        Assert.Equal("work", failure.CalendarId);
        Assert.Equal("新規登録確認", failure.Operation);
        Assert.Equal("AmbiguousCreate", failure.FailureCategory);
        Assert.Null(failure.ExceptionMessage);
        var dirty = Assert.Single(diagnostics.DirtyItems);
        Assert.Equal(failure.LocalId, dirty.LocalId);
        Assert.Contains("Google Event IDのない未同期予定", dirty.FailureReason);
    }

    [Fact]
    public async Task LoadDiagnosticsAsync_HidesFailureDiagnosticsForItemsThatAreNoLongerDirty()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnInsert = true };
        var settings = CreateSettings("work");
        settings.EnableSyncDiagnostics = true;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "stale diagnostic target",
            Start = new DateTimeOffset(2026, 1, 4, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 4, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(local);
        var service = new GoogleCalendarSyncService(repository, api);
        await service.SyncAsync(settings);
        Assert.Single((await service.LoadDiagnosticsAsync(settings)).Failures);

        await repository.MarkSyncedByIdsAsync([local.Id]);
        var diagnostics = await service.LoadDiagnosticsAsync(settings);

        Assert.Empty(diagnostics.Failures);
        Assert.Empty(diagnostics.DirtyItems);
    }

    [Fact]
    public async Task SyncAsync_KeepsOnlyCurrentFailuresWhenSomeDirtyItemsSucceed()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        api.FailedInsertTitles.Add("still failing");
        var settings = CreateSettings("work");
        settings.EnableSyncDiagnostics = true;
        var succeeds = new CalendarEvent
        {
            CalendarId = "work",
            Title = "now succeeds",
            Start = new DateTimeOffset(2026, 1, 4, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 4, 10, 0, 0, TimeSpan.Zero)
        };
        var fails = new CalendarEvent
        {
            CalendarId = "work",
            Title = "still failing",
            Start = new DateTimeOffset(2026, 1, 4, 11, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 4, 12, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(succeeds);
        await repository.SaveEventAsync(fails);
        var service = new GoogleCalendarSyncService(repository, api);

        var result = await service.SyncAsync(settings);
        var diagnostics = await service.LoadDiagnosticsAsync(settings);

        Assert.Equal(0, result.Pushed);
        Assert.Equal(2, result.Failed);
        Assert.Equal(2, diagnostics.Failures.Count);
        Assert.All(diagnostics.Failures, failure =>
        {
            Assert.Equal("(予定内容は診断に記録しません)", failure.Title);
            Assert.Equal("AmbiguousCreate", failure.FailureCategory);
        });
        Assert.Equal(2, (await repository.LoadDirtyEventsAsync()).Count);
    }

    [Fact]
    public async Task ClearSyncDiagnosticsAsync_RemovesLogsButKeepsDirtyItems()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnInsert = true };
        var settings = CreateSettings("work");
        settings.EnableSyncDiagnostics = true;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "dirty remains",
            Start = new DateTimeOffset(2026, 1, 4, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 4, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(local);
        var service = new GoogleCalendarSyncService(repository, api);
        await service.SyncAsync(settings);

        await service.ClearSyncDiagnosticsAsync();
        var diagnostics = await service.LoadDiagnosticsAsync(settings);

        Assert.Null(diagnostics.LastResult);
        Assert.Empty(diagnostics.History);
        Assert.Empty(diagnostics.Failures);
        var dirty = Assert.Single(diagnostics.DirtyItems);
        Assert.Equal(local.Id, dirty.LocalId);
        Assert.Null(dirty.ErrorMessage);
    }

    [Fact]
    public async Task SyncAsync_DoesNotMixCalendarsWithSameRemoteEventId()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work", "private");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        api.UpsertRemote("work", new Event
        {
            Id = "same-id",
            ETag = "work-same-id-etag",
            Summary = "work remote",
            Start = DateTimeEvent(2026, 1, 5, 9),
            End = DateTimeEvent(2026, 1, 5, 10),
            Status = "confirmed"
        });
        var privateLocal = new CalendarEvent
        {
            CalendarId = "private",
            GoogleEventId = "same-id",
            Title = "private local update",
            Start = new DateTimeOffset(2026, 1, 5, 11, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(privateLocal);
        api.UpsertRemote("private", new Event
        {
            Id = "same-id",
            ETag = "private-same-id-etag",
            Summary = "private remote old",
            Start = DateTimeEvent(2026, 1, 5, 11),
            End = DateTimeEvent(2026, 1, 5, 12),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var approval = await ConfirmPreviewAsync(service, settings, api);
        await service.SyncAsync(settings, refreshReminderMetadataAfterSync: false, previewApproval: approval);

        Assert.Equal("work remote", api.EventsByCalendar["work"]["same-id"].Summary);
        Assert.Equal("private local update", api.EventsByCalendar["private"]["same-id"].Summary);
        var localEvents = await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero));
        Assert.Contains(localEvents, item => item.CalendarId == "work" && item.GoogleEventId == "same-id" && item.Title == "work remote");
        Assert.Contains(localEvents, item => item.CalendarId == "private" && item.GoogleEventId == "same-id" && item.Title == "private local update");
    }

    [Fact]
    public async Task SyncAsync_DoesNotOverwriteDirtyLocalEventWithRemoteChangeByDefault()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-1",
            Title = "local dirty",
            Start = new DateTimeOffset(2026, 1, 6, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 6, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-1",
            Summary = "remote update",
            Start = DateTimeEvent(2026, 1, 6, 9),
            End = DateTimeEvent(2026, 1, 6, 10),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        await service.PullAsync(settings);

        var stored = (await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1))).Single();
        Assert.Equal("local dirty", stored.Title);
        Assert.True(stored.IsDirty);
        Assert.Equal("remote update", api.EventsByCalendar["work"]["remote-1"].Summary);
    }

    [Fact]
    public async Task PullAsync_ClearsPreviousPullFailureDiagnosticsAfterSuccessfulPull()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnList = true };
        var settings = CreateSettings("work");
        var service = new GoogleCalendarSyncService(repository, api);
        await service.PullAsync(settings);
        Assert.Single((await service.LoadDiagnosticsAsync(settings)).Failures);
        api.ThrowOnList = false;
        api.UpsertRemote("work", new Event
        {
            Id = "remote-pull-success",
            Summary = "pull success",
            Start = DateTimeEvent(2026, 1, 6, 9),
            End = DateTimeEvent(2026, 1, 6, 10),
            Status = "confirmed"
        });

        var pulled = await service.PullAsync(settings);
        var diagnostics = await service.LoadDiagnosticsAsync(settings);

        Assert.Equal(1, pulled);
        Assert.Empty(diagnostics.Failures);
    }

    [Fact]
    public async Task SyncAsync_PushesDirtyEventOutsideConfiguredCalendars()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("primary");
        await repository.SaveEventAsync(new CalendarEvent
        {
            CalendarId = "team",
            Title = "dirty team",
            Start = new DateTimeOffset(2026, 1, 7, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 7, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        });
        var service = new GoogleCalendarSyncService(repository, api);

        await service.SyncAsync(settings);

        Assert.DoesNotContain(api.Operations, item => item == "list:team");
        var stored = (await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 1, 7, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 8, 0, 0, 0, TimeSpan.Zero))).Single();
        Assert.True(stored.IsDirty);
        Assert.Null(stored.GoogleEventId);
    }

    [Theory]
    [InlineData("[\"RRULE:FREQ=WEEKLY;COUNT=4\"]", "RRULE:FREQ=WEEKLY;COUNT=4")]
    [InlineData(null, null)]
    public async Task SyncAsync_RecurringMasterUpdatesOrClearsGoogleRecurrence(string? localRecurrence, string? expectedRule)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-master",
            Title = "local master",
            Start = new DateTimeOffset(2026, 8, 3, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.Zero),
            RecurrenceJson = localRecurrence,
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            ETag = "recurrence-etag",
            Summary = "remote master",
            Start = DateTimeEvent(2026, 8, 3, 9),
            End = DateTimeEvent(2026, 8, 3, 10),
            Status = "confirmed",
            Recurrence = ["RRULE:FREQ=DAILY;COUNT=9"]
        });

        var service = new GoogleCalendarSyncService(repository, api);
        var approval = await ConfirmPreviewAsync(service, settings, api);
        await service.SyncAsync(settings, refreshReminderMetadataAfterSync: false, previewApproval: approval);

        var recurrence = api.EventsByCalendar["work"][local.GoogleEventId].Recurrence;
        Assert.Equal(expectedRule, recurrence?.SingleOrDefault());
    }

    [Fact]
    public async Task SyncAsync_RecurrenceExceptionDoesNotChangeGoogleMasterRecurrence()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-exception",
            RecurringEventId = "remote-master",
            IsRecurrenceException = true,
            OriginalStart = new DateTimeOffset(2026, 8, 4, 9, 0, 0, TimeSpan.Zero),
            Title = "local exception",
            Start = new DateTimeOffset(2026, 8, 4, 11, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 4, 12, 0, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=YEARLY\"]",
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            RecurringEventId = "remote-master",
            Summary = "remote exception",
            Start = DateTimeEvent(2026, 8, 4, 9),
            End = DateTimeEvent(2026, 8, 4, 10),
            OriginalStartTime = DateTimeEvent(2026, 8, 4, 9),
            Status = "confirmed",
            Recurrence = ["RRULE:FREQ=DAILY;COUNT=9"]
        });

        await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal("RRULE:FREQ=DAILY;COUNT=9", api.EventsByCalendar["work"][local.GoogleEventId].Recurrence!.Single());
    }

    [Fact]
    public async Task SyncAsync_NormalUpdatePreservesUnmanagedGoogleFields()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-unmanaged",
            Title = "local title",
            Start = new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-unmanaged",
            ETag = "unmanaged-etag",
            Summary = "remote title",
            Start = DateTimeEvent(2026, 7, 1, 9),
            End = DateTimeEvent(2026, 7, 1, 10),
            Status = "confirmed",
            Attendees = [new EventAttendee { Email = "guest@example.test" }],
            Visibility = "private",
            Transparency = "transparent",
            Attachments = [new EventAttachment { Title = "agenda" }],
            ExtendedProperties = new Event.ExtendedPropertiesData
            {
                Private__ = new Dictionary<string, string> { ["source"] = "google" }
            },
            ConferenceData = new ConferenceData { ConferenceId = "meet-123" }
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var approval = await ConfirmPreviewAsync(service, settings, api);
        await service.SyncAsync(settings, refreshReminderMetadataAfterSync: false, previewApproval: approval);

        var updated = api.EventsByCalendar["work"]["remote-unmanaged"];
        Assert.Equal("local title", updated.Summary);
        Assert.Contains(updated.Attendees!, attendee => attendee.Email == "guest@example.test");
        Assert.Equal("private", updated.Visibility);
        Assert.Equal("transparent", updated.Transparency);
        Assert.Equal("agenda", Assert.Single(updated.Attachments!).Title);
        Assert.Equal("google", updated.ExtendedProperties!.Private__["source"]);
        Assert.Equal("meet-123", updated.ConferenceData!.ConferenceId);
    }

    [Fact]
    public async Task SyncAsync_ConditionalUpdateConflictKeepsLocalEventDirty()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnConditionalUpdate = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-conditional-conflict",
            Title = "local update",
            Start = new DateTimeOffset(2026, 7, 3, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 7, 3, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-conditional-conflict",
            ETag = "etag-1",
            Summary = "remote",
            Start = DateTimeEvent(2026, 7, 3, 9),
            End = DateTimeEvent(2026, 7, 3, 10),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var approval = await ConfirmPreviewAsync(service, settings, api);
        var result = await service.SyncAsync(settings, refreshReminderMetadataAfterSync: false, previewApproval: approval);

        Assert.Equal(1, result.Failed);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
    }

    [Fact]
    public async Task SyncAsync_UpdateNotFoundAfterSuccessfulGetHoldsLocalEdit()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnUpdateNotFound = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-disappeared",
            Title = "local replacement",
            Description = "local description",
            Start = new DateTimeOffset(2026, 7, 4, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 7, 4, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true,
            LastSyncedGoogleEtag = "original-etag"
        };
        await repository.SaveEventAsync(local);
        await repository.SaveSyncTokenAsync("work", "keep-token");
        api.UpsertRemote("work", new Event
        {
            Id = "remote-disappeared",
            ETag = "original-etag",
            Summary = "stale remote title",
            Description = "stale remote description",
            Start = DateTimeEvent(2026, 7, 4, 9),
            End = DateTimeEvent(2026, 7, 4, 10),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var result = await service.SyncAsync(settings);

        Assert.Equal(0, result.Recreated);
        Assert.Equal(1, result.Failed);
        Assert.DoesNotContain(api.Operations, operation => operation.StartsWith("insert:", StringComparison.Ordinal));
        var preserved = Assert.Single(await repository.LoadDirtyEventsAsync(), item => item.Id == local.Id);
        Assert.Equal("remote-disappeared", preserved.GoogleEventId);
        Assert.Equal("keep-token", await repository.GetSyncTokenAsync("work"));
    }

    [Fact]
    public async Task SyncAsync_GetNotFoundForExistingGoogleId_HoldsInsteadOfCreatingReplacement()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnGetNotFound = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "local-missing-google", CalendarId = "work", GoogleEventId = "existing-google-id",
            Title = "local edit", Start = new DateTimeOffset(2026, 7, 5, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 7, 5, 10, 0, 0, TimeSpan.Zero), IsDirty = true,
            LastSyncedGoogleEtag = "last-etag"
        };
        await repository.SaveEventAsync(local);
        await repository.SaveSyncTokenAsync("work", "keep-token");

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal(1, result.Failed);
        Assert.Equal(0, result.Recreated);
        Assert.DoesNotContain(api.Operations, operation => operation.StartsWith("insert:", StringComparison.Ordinal));
        var preserved = Assert.Single(await repository.LoadDirtyEventsAsync(), item => item.Id == local.Id);
        Assert.Equal("existing-google-id", preserved.GoogleEventId);
        Assert.Equal("local edit", preserved.Title);
        Assert.Equal("keep-token", await repository.GetSyncTokenAsync("work"));
    }

    [Fact]
    public async Task SyncDirtyEventsAsync_PushesOnlySelectedDirtyLocalIds()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var selected = new CalendarEvent
        {
            CalendarId = "work",
            Title = "selected",
            Start = new DateTimeOffset(2026, 1, 7, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 7, 10, 0, 0, TimeSpan.Zero)
        };
        var untouched = new CalendarEvent
        {
            CalendarId = "work",
            Title = "untouched",
            Start = new DateTimeOffset(2026, 1, 7, 11, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 7, 12, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(selected);
        await repository.SaveEventAsync(untouched);
        var service = new GoogleCalendarSyncService(repository, api);

        var result = await service.SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { selected.Id });

        Assert.Equal(0, result.Pushed);
        Assert.Equal(2, result.Failed);
        var stored = await repository.LoadDirtyEventsAsync();
        Assert.Contains(stored, item => item.Id == selected.Id);
        Assert.Contains(stored, item => item.Id == untouched.Id);
        Assert.Empty(api.Operations);
    }

    [Theory]
    [InlineData(SyncConflictPolicy.SkipLocalDirty, 0, 0, 1, true)]
    [InlineData(SyncConflictPolicy.PreferLocal, 1, 0, 0, false)]
    [InlineData(SyncConflictPolicy.PreferGoogle, 0, 1, 0, false)]
    public async Task SyncAsync_InitialFullAppliesConflictPolicyToLinkedDirtyEvent(
        SyncConflictPolicy policy,
        int expectedPushed,
        int expectedPulled,
        int expectedSkipped,
        bool remainsDirty)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = policy;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-initial-conflict",
            Title = "local title",
            Start = new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            ETag = "initial-conflict-etag",
            Summary = "remote title",
            Start = DateTimeEvent(2026, 8, 1, 9),
            End = DateTimeEvent(2026, 8, 1, 10),
            Status = "confirmed"
        });

        var service = new GoogleCalendarSyncService(repository, api);
        var approval = await ConfirmPreviewAsync(service, settings, api);
        var result = await service.SyncAsync(settings, refreshReminderMetadataAfterSync: false, previewApproval: approval);

        Assert.Equal(expectedPushed, result.Pushed);
        Assert.Equal(expectedPulled, result.Pulled);
        Assert.Equal(expectedSkipped, result.Skipped);
        Assert.Equal(remainsDirty, (await repository.FindEventByIdAsync(local.Id))!.IsDirty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncAsync_FullSyncKeepsOldDirtyLinkedEventWithoutFallbackLookupWhenItIsListed(bool recoverAfter410)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { HonorInitialFullTimeMin = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.SkipLocalDirty;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-old-conflict",
            LastSyncedGoogleEtag = "etag-before-remote-change",
            Title = "local title",
            Start = DateTimeOffset.Now.AddYears(-6),
            End = DateTimeOffset.Now.AddYears(-6).AddHours(1),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            ETag = "etag-after-remote-change",
            Summary = "remote title",
            Start = DateTimeEvent(DateTime.Today.Year - 6, 1, 2, 9),
            End = DateTimeEvent(DateTime.Today.Year - 6, 1, 2, 10),
            Status = "confirmed"
        });
        if (recoverAfter410)
        {
            await repository.SaveSyncTokenAsync("work", "stale-full-sync-token");
            api.StaleSyncTokens.Add("stale-full-sync-token");
        }

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal(0, result.Pushed);
        Assert.Equal(1, result.Skipped);
        Assert.DoesNotContain(api.Operations, operation => operation == "get:work:remote-old-conflict");
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
    }

    [Fact]
    public async Task SyncAsync_FullSyncAdvancesTokenWhenOldDirtyLinkedEventIsIncludedWithoutFallbackLookup()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { HonorInitialFullTimeMin = true, GetFailuresRemaining = 1 };
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-old-lookup-failure",
            Title = "local title",
            Start = DateTimeOffset.Now.AddYears(-6),
            End = DateTimeOffset.Now.AddYears(-6).AddHours(1),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            Summary = "remote title",
            Start = DateTimeEvent(DateTime.Today.Year - 6, 1, 2, 9),
            End = DateTimeEvent(DateTime.Today.Year - 6, 1, 2, 10),
            Status = "confirmed"
        });

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal(0, result.Failed);
        Assert.Equal(0, result.Pushed);
        Assert.Equal(1, result.Skipped);
        Assert.DoesNotContain(api.Operations, operation => operation == "get:work:remote-old-lookup-failure");
        Assert.Null(await repository.GetSyncTokenAsync("work"));
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
    }

    [Theory]
    [InlineData(SyncConflictPolicy.SkipLocalDirty, 0, 0, 1, true, "local title")]
    [InlineData(SyncConflictPolicy.PreferLocal, 1, 0, 0, false, "local title")]
    [InlineData(SyncConflictPolicy.PreferGoogle, 0, 1, 0, false, "remote title")]
    public async Task SyncDirtyEventsAsync_LinkedDirtyEventAppliesConflictPolicy(
        SyncConflictPolicy policy,
        int expectedPushed,
        int expectedPulled,
        int expectedSkipped,
        bool remainsDirty,
        string expectedTitle)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = policy;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-dirty-conflict",
            Title = "local title",
            Start = new DateTimeOffset(2026, 8, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 2, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            ETag = "dirty-conflict-etag",
            Summary = "remote title",
            Start = DateTimeEvent(2026, 8, 2, 9),
            End = DateTimeEvent(2026, 8, 2, 10),
            Status = "confirmed"
        });

        var service = new GoogleCalendarSyncService(repository, api);
        var approval = await ConfirmPreviewAsync(service, settings, api);
        var result = await service.SyncDirtyEventsAsync(
            settings,
            new HashSet<string>(StringComparer.Ordinal) { local.Id },
            previewApproval: approval);

        Assert.Equal(expectedPushed, result.Pushed);
        Assert.Equal(expectedPulled, result.Pulled);
        Assert.Equal(expectedSkipped, result.Skipped);
        Assert.Equal(remainsDirty, (await repository.FindEventByIdAsync(local.Id))!.IsDirty);
        Assert.Equal(expectedTitle, (await repository.FindEventByIdAsync(local.Id))!.Title);
    }

    [Fact]
    public async Task SyncDirtyEventsAsync_PushesDirtyLinkedEventWhenRemoteEtagIsUnchanged()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.SkipLocalDirty;
        var local = new CalendarEvent
        {
            CalendarId = "work", GoogleEventId = "remote-unchanged-etag", LastSyncedGoogleEtag = "etag-1",
            Title = "local title", Start = new DateTimeOffset(2026, 8, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 2, 10, 0, 0, TimeSpan.Zero), IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event { Id = local.GoogleEventId, ETag = "etag-1", Summary = "remote title", Start = DateTimeEvent(2026, 8, 2, 9), End = DateTimeEvent(2026, 8, 2, 10), Status = "confirmed" });

        var result = await new GoogleCalendarSyncService(repository, api).SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { local.Id });

        Assert.Equal(1, result.Pushed);
        var stored = (await repository.FindEventByIdAsync(local.Id))!;
        Assert.False(stored.IsDirty);
        Assert.Equal("fake-etag-1", stored.LastSyncedGoogleEtag);
    }

    public static IEnumerable<object[]> LinkedDirtyEtagCases()
    {
        foreach (var syncPath in new[] { "InitialFull", "RecoveryFull", "DirtyOnly" })
        {
            foreach (var etagState in new[] { "Unchanged", "Changed", "Missing" })
            {
                foreach (var policy in Enum.GetValues<SyncConflictPolicy>())
                {
                    yield return [syncPath, etagState, policy];
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(LinkedDirtyEtagCases))]
    public async Task LinkedDirtyEvent_UsesEtagBaselineAcrossAllRemoteSyncPaths(
        string syncPath,
        string etagState,
        SyncConflictPolicy policy)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = policy;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = $"etag-{syncPath}-{etagState}-{policy}",
            LastSyncedGoogleEtag = etagState switch
            {
                "Unchanged" => "etag-baseline",
                "Changed" => "etag-old",
                _ => null
            },
            Title = "local title",
            Start = new DateTimeOffset(2026, 8, 4, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 4, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            ETag = etagState == "Unchanged" ? "etag-baseline" : "etag-remote",
            Summary = "remote title",
            Start = DateTimeEvent(2026, 8, 4, 9),
            End = DateTimeEvent(2026, 8, 4, 10),
            Status = "confirmed"
        });

        if (syncPath == "RecoveryFull")
        {
            await repository.SaveSyncTokenAsync("work", "stale-etag-token");
            api.StaleSyncTokens.Add("stale-etag-token");
        }

        var service = new GoogleCalendarSyncService(repository, api);
        var approval = await ConfirmPreviewAsync(service, settings, api);
        var result = syncPath == "DirtyOnly"
            ? await service.SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { local.Id }, previewApproval: approval)
            : await service.SyncAsync(settings, refreshReminderMetadataAfterSync: false, previewApproval: approval);

        var isTrueConflict = etagState != "Unchanged";
        var canAuthorize = true;
        var shouldPull = isTrueConflict && canAuthorize && policy == SyncConflictPolicy.PreferGoogle;
        var shouldSkip = isTrueConflict && (policy == SyncConflictPolicy.SkipLocalDirty || !canAuthorize);
        var shouldPush = !shouldPull && !shouldSkip;
        var stored = (await repository.FindEventByIdAsync(local.Id))!;

        Assert.Equal(shouldPush ? 1 : 0, result.Pushed);
        Assert.Equal(shouldPull ? 1 : 0, result.Pulled);
        Assert.Equal(shouldSkip ? 1 : 0, result.Skipped);
        Assert.Equal(shouldSkip, stored.IsDirty);
        Assert.Equal(shouldPull ? "remote title" : "local title", stored.Title);
        if (shouldPush)
        {
            Assert.StartsWith("fake-etag-", stored.LastSyncedGoogleEtag);
        }
        else if (shouldPull)
        {
            Assert.Equal("etag-remote", stored.LastSyncedGoogleEtag);
        }
    }

    [Theory]
    [InlineData(SyncConflictPolicy.PreferLocal)]
    [InlineData(SyncConflictPolicy.PreferGoogle)]
    public async Task LinkedDirtyConflictWithoutTrustedSnapshot_IsHeldInsteadOfOverwritingEitherSide(
        SyncConflictPolicy policy)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = policy;
        var local = new CalendarEvent
        {
            Id = $"missing-snapshot-{policy}",
            CalendarId = "work",
            GoogleEventId = $"missing-snapshot-remote-{policy}",
            LastSyncedGoogleEtag = "etag-before-remote-edit",
            Title = "local title",
            Start = new DateTimeOffset(2026, 8, 5, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 5, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true,
            DirtyFields = "Title"
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            ETag = "etag-after-remote-edit",
            Summary = "remote title",
            Start = DateTimeEvent(2026, 8, 5, 9),
            End = DateTimeEvent(2026, 8, 5, 10),
            Status = "confirmed"
        });

        var preview = await new GoogleCalendarSyncService(repository, api).PreviewAsync(settings);
        Assert.Empty(preview.PushItems);
        Assert.Empty(preview.PullItems);
        Assert.Contains(preview.ConflictItems, item => item.LocalId == local.Id);
        api.Operations.Clear();

        var result = await new GoogleCalendarSyncService(repository, api).SyncDirtyEventsAsync(
            settings, new HashSet<string>(StringComparer.Ordinal) { local.Id });

        Assert.Equal(0, result.Pushed);
        Assert.Equal(0, result.Pulled);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(1, result.Conflicts);
        Assert.DoesNotContain(api.Operations, operation => operation.StartsWith("update:", StringComparison.Ordinal));
        var stored = (await repository.FindEventByIdAsync(local.Id))!;
        Assert.True(stored.IsDirty);
        Assert.Equal("local title", stored.Title);
        Assert.Equal("remote title", api.EventsByCalendar["work"][local.GoogleEventId!].Summary);
    }

    [Fact]
    public async Task ConfirmedPreviewApproval_DoesNotAuthorizeConflictAddedAfterPreview()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var reviewed = CreateUntrustedConflict("reviewed", "reviewed-remote");
        await repository.SaveEventAsync(reviewed);
        api.UpsertRemote("work", CreateRemoteConflict(reviewed.GoogleEventId!, "remote reviewed"));
        var service = new GoogleCalendarSyncService(repository, api);

        var preview = await service.PreviewAsync(settings);
        Assert.Contains(preview.UntrustedConflictApprovals, item => item.LocalId == reviewed.Id);
        var approval = preview.CreateApproval();

        var addedAfterPreview = CreateUntrustedConflict("late", "late-remote");
        await repository.SaveEventAsync(addedAfterPreview);
        api.UpsertRemote("work", CreateRemoteConflict(addedAfterPreview.GoogleEventId!, "remote late"));

        var result = await service.SyncDirtyEventsAsync(
            settings,
            new HashSet<string>(StringComparer.Ordinal) { reviewed.Id, addedAfterPreview.Id },
            previewApproval: approval);

        Assert.Equal(1, result.Pushed);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(1, result.Conflicts);
        Assert.Equal("local reviewed", api.EventsByCalendar["work"][reviewed.GoogleEventId!].Summary);
        Assert.Equal("remote late", api.EventsByCalendar["work"][addedAfterPreview.GoogleEventId!].Summary);
        Assert.True((await repository.FindEventByIdAsync(addedAfterPreview.Id))!.IsDirty);
    }

    [Fact]
    public async Task ConfirmedPreviewApproval_IsInvalidatedWhenReviewedLocalRevisionChanges()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = CreateUntrustedConflict("review-revision", "review-revision-remote");
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", CreateRemoteConflict(local.GoogleEventId!, "remote title"));
        var service = new GoogleCalendarSyncService(repository, api);
        var approval = (await service.PreviewAsync(settings)).CreateApproval();

        var changedLocal = (await repository.FindEventByIdAsync(local.Id))!;
        changedLocal.Title = "edited after confirmation";
        await repository.SaveEventAsync(changedLocal);
        api.ChangedRemoteKeys.Add($"work:{local.GoogleEventId}");

        var result = await service.SyncDirtyEventsAsync(
            settings,
            new HashSet<string>(StringComparer.Ordinal) { local.Id },
            previewApproval: approval);

        Assert.Equal(0, result.Pushed);
        Assert.Equal(0, result.Pulled);
        Assert.Equal(1, result.Skipped);
        Assert.Equal("edited after confirmation", (await repository.FindEventByIdAsync(local.Id))!.Title);
        Assert.Equal("remote title", api.EventsByCalendar["work"][local.GoogleEventId!].Summary);
    }

    [Fact]
    public async Task ConfirmedPreviewApproval_IsInvalidatedWhenRemoteEtagChanges()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferGoogle;
        var local = CreateUntrustedConflict("review-remote-etag", "review-remote-etag-remote");
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", CreateRemoteConflict(local.GoogleEventId!, "remote preview title"));
        var service = new GoogleCalendarSyncService(repository, api);
        var approval = (await service.PreviewAsync(settings)).CreateApproval();
        var changedRemote = CreateRemoteConflict(local.GoogleEventId!, "remote changed title");
        changedRemote.ETag = "new-etag";
        api.UpsertRemote("work", changedRemote);

        var result = await service.SyncDirtyEventsAsync(
            settings,
            new HashSet<string>(StringComparer.Ordinal) { local.Id },
            previewApproval: approval);

        Assert.Equal(0, result.Pushed);
        Assert.Equal(0, result.Pulled);
        Assert.Equal(1, result.Skipped);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
        Assert.Equal("remote changed title", api.EventsByCalendar["work"][local.GoogleEventId!].Summary);
    }

    [Theory]
    [InlineData("binding")]
    [InlineData("policy")]
    [InlineData("calendar")]
    public async Task ConfirmedPreviewApproval_IsInvalidatedWhenBindingPolicyOrCalendarChanges(string change)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = CreateUntrustedConflict($"review-{change}-change", $"review-{change}-remote");
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", CreateRemoteConflict(local.GoogleEventId!, "remote title"));
        var service = new GoogleCalendarSyncService(repository, api);
        var approval = (await service.PreviewAsync(settings)).CreateApproval();

        if (change == "binding")
        {
            settings.GoogleCalendarSyncBinding = settings.GoogleCalendarSyncBinding! with
            {
                BindingId = Guid.NewGuid().ToString("N")
            };
        }
        else if (change == "policy")
        {
            settings.SyncConflictPolicy = SyncConflictPolicy.PreferGoogle;
        }
        else
        {
            var moved = (await repository.FindEventByIdAsync(local.Id))!;
            moved.CalendarId = "other";
            await repository.SaveEventAsync(moved);
            api.UpsertRemote("other", CreateRemoteConflict(local.GoogleEventId!, "remote title"));
        }

        var result = await service.SyncDirtyEventsAsync(
            settings,
            new HashSet<string>(StringComparer.Ordinal) { local.Id },
            previewApproval: approval);

        Assert.Equal(0, result.Pushed);
        Assert.Equal(0, result.Pulled);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(1, result.Conflicts);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
        var expectedCalendar = change == "calendar" ? "other" : "work";
        Assert.Equal("remote title", api.EventsByCalendar[expectedCalendar][local.GoogleEventId!].Summary);
    }

    [Fact]
    public async Task ConfirmedPreviewApproval_CannotBeReusedForAnotherReviewedConflict()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var first = CreateUntrustedConflict("review-one-use-first", "review-one-use-first-remote");
        var second = CreateUntrustedConflict("review-one-use-second", "review-one-use-second-remote");
        await repository.SaveEventAsync(first);
        await repository.SaveEventAsync(second);
        api.UpsertRemote("work", CreateRemoteConflict(first.GoogleEventId!, "remote first"));
        api.UpsertRemote("work", CreateRemoteConflict(second.GoogleEventId!, "remote second"));
        var service = new GoogleCalendarSyncService(repository, api);
        var preview = await service.PreviewAsync(settings);
        Assert.Equal(2, preview.UntrustedConflictApprovals.Count);
        RearmPreviewEvents(preview, api);
        var approval = preview.CreateApproval();

        var firstResult = await service.SyncDirtyEventsAsync(
            settings,
            new HashSet<string>(StringComparer.Ordinal) { first.Id },
            previewApproval: approval);
        var secondResult = await service.SyncDirtyEventsAsync(
            settings,
            new HashSet<string>(StringComparer.Ordinal) { second.Id },
            previewApproval: approval);

        Assert.Equal(1, firstResult.Pushed);
        Assert.Equal(0, secondResult.Pushed);
        Assert.Equal(1, secondResult.Skipped);
        Assert.Equal(1, secondResult.Conflicts);
        Assert.Equal("local review-one-use-first", api.EventsByCalendar["work"][first.GoogleEventId!].Summary);
        Assert.Equal("remote second", api.EventsByCalendar["work"][second.GoogleEventId!].Summary);
        Assert.True((await repository.FindEventByIdAsync(second.Id))!.IsDirty);
    }

    [Fact]
    public async Task LegacyBooleanConflictOverride_IsRejectedInsteadOfAuthorizingUnreviewedChanges()
    {
        var repository = await CreateRepositoryAsync();
        var service = new GoogleCalendarSyncService(repository, new FakeGoogleCalendarApi());
        var settings = CreateSettings("work");

#pragma warning disable CS0618
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SyncAsync(
            settings, refreshReminderMetadataAfterSync: false, CancellationToken.None,
            allowUntrustedConflictPolicyOverride: true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SyncDirtyEventsAsync(
            settings, new HashSet<string>(StringComparer.Ordinal), CancellationToken.None,
            allowUntrustedConflictPolicyOverride: true));
#pragma warning restore CS0618
    }

    private static CalendarEvent CreateUntrustedConflict(string localId, string remoteId) => new()
    {
        Id = localId,
        CalendarId = "work",
        GoogleEventId = remoteId,
        LastSyncedGoogleEtag = "etag-before-remote-edit",
        Title = $"local {localId}",
        Start = new DateTimeOffset(2026, 8, 5, 9, 0, 0, TimeSpan.Zero),
        End = new DateTimeOffset(2026, 8, 5, 10, 0, 0, TimeSpan.Zero),
        IsDirty = true,
        DirtyFields = "Title"
    };

    private static Event CreateRemoteConflict(string id, string title) => new()
    {
        Id = id,
        ETag = "etag-after-remote-edit",
        Summary = title,
        Start = DateTimeEvent(2026, 8, 5, 9),
        End = DateTimeEvent(2026, 8, 5, 10),
        Status = "confirmed"
    };

    [Theory]
    [InlineData(SyncConflictPolicy.SkipLocalDirty)]
    [InlineData(SyncConflictPolicy.PreferLocal)]
    [InlineData(SyncConflictPolicy.PreferGoogle)]
    public async Task SyncDirtyEventsAsync_LinkedRemoteLookupFailureDoesNotExecuteIncompleteConflictPlan(SyncConflictPolicy policy)
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { GetFailuresRemaining = 1 };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = policy;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-lookup-failure",
            Title = "local title",
            Start = new DateTimeOffset(2026, 8, 3, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = local.GoogleEventId,
            Summary = "remote title",
            Start = DateTimeEvent(2026, 8, 3, 9),
            End = DateTimeEvent(2026, 8, 3, 10),
            Status = "confirmed"
        });

        var result = await new GoogleCalendarSyncService(repository, api).SyncDirtyEventsAsync(
            settings,
            new HashSet<string>(StringComparer.Ordinal) { local.Id });

        Assert.Equal(0, result.Pushed);
        Assert.Equal(0, result.Pulled);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(1, result.Failed);
        Assert.DoesNotContain(api.Operations, item => item.StartsWith("update:work:remote-lookup-failure", StringComparison.Ordinal));
        var stored = await repository.FindEventByIdAsync(local.Id);
        Assert.NotNull(stored);
        Assert.True(stored.IsDirty);
        Assert.Equal("remote title", api.EventsByCalendar["work"]["remote-lookup-failure"].Summary);
    }

    [Fact]
    public async Task SyncDirtyEventsAsync_PreservesFailureDiagnosticsForUnselectedDirtyItems()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        api.FailedInsertTitles.Add("retry selected");
        api.FailedInsertTitles.Add("keep failure");
        var settings = CreateSettings("work");
        settings.EnableSyncDiagnostics = true;
        var selected = new CalendarEvent
        {
            CalendarId = "work",
            Title = "retry selected",
            Start = new DateTimeOffset(2026, 1, 7, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 7, 10, 0, 0, TimeSpan.Zero)
        };
        var untouched = new CalendarEvent
        {
            CalendarId = "work",
            Title = "keep failure",
            Start = new DateTimeOffset(2026, 1, 7, 11, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 7, 12, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(selected);
        await repository.SaveEventAsync(untouched);
        var service = new GoogleCalendarSyncService(repository, api);
        await service.SyncAsync(settings);
        Assert.Equal(2, (await service.LoadDiagnosticsAsync(settings)).Failures.Count);

        api.FailedInsertTitles.Remove("retry selected");
        var result = await service.SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { selected.Id });
        var diagnostics = await service.LoadDiagnosticsAsync(settings);

        Assert.Equal(0, result.Pushed);
        Assert.Equal(2, result.Failed);
        Assert.Equal(2, diagnostics.Failures.Count);
        var failure = Assert.Single(diagnostics.Failures, item => item.LocalId == untouched.Id);
        Assert.Equal(untouched.Id, failure.LocalId);
        Assert.Equal("(予定内容は診断に記録しません)", failure.Title);
        var dirty = Assert.Single(diagnostics.DirtyItems, item => item.LocalId == untouched.Id);
        Assert.Equal(untouched.Id, dirty.LocalId);
        Assert.Contains("Google Event IDのない未同期予定", dirty.FailureReason);
    }

    [Fact]
    public async Task SyncDirtyEventsAsync_InsertsBlankGoogleEventIdInsteadOfLinkingExactRemoteMatch()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "retry target",
            Location = "room",
            Start = new DateTimeOffset(2026, 1, 8, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-existing",
            Summary = "retry target",
            Location = "room",
            Start = DateTimeEvent(2026, 1, 8, 9),
            End = DateTimeEvent(2026, 1, 8, 10),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var result = await service.SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { local.Id });

        Assert.Equal(1, result.Failed);
        Assert.Empty(api.Operations);
        var stored = (await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1))).Single();
        Assert.True(stored.IsDirty);
        Assert.Null(stored.GoogleEventId);
    }

    [Fact]
    public async Task SyncDirtyEventsAsync_InsertsLocalCreateEvenWhenStructurallyMatchingRemoteExists()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "new local target",
            Location = "room",
            Start = new DateTimeOffset(2026, 1, 8, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-existing",
            Summary = "new local target",
            Location = "room",
            Start = DateTimeEvent(2026, 1, 8, 9),
            End = DateTimeEvent(2026, 1, 8, 10),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var result = await service.SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { local.Id });

        Assert.Equal(1, result.Failed);
        Assert.Empty(api.Operations);
        var stored = (await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1)))
            .Single(item => item.Id == local.Id);
        Assert.True(stored.IsDirty);
        Assert.Null(stored.GoogleEventId);
    }

    [Fact]
    public async Task SyncAsync_InsertsBlankGoogleEventIdLocalEventEvenWhenMatchingRemoteExists()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "normal sync local create",
            Location = "same room",
            Start = new DateTimeOffset(2026, 1, 8, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 10, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-same-shape",
            Summary = "normal sync local create",
            Location = "same room",
            Start = DateTimeEvent(2026, 1, 8, 9),
            End = DateTimeEvent(2026, 1, 8, 10),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var result = await service.SyncAsync(settings);

        Assert.Equal(1, result.Failed);
        Assert.Empty(api.Operations);
        var stored = (await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1)))
            .Single(item => item.Id == local.Id);
        Assert.True(stored.IsDirty);
        Assert.Null(stored.GoogleEventId);
    }

    [Fact]
    public async Task SyncAsync_PullsGooglePopupReminderIntoLocalReminder()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        api.UpsertRemote("work", new Event
        {
            Id = "remote-popup",
            Summary = "popup reminder",
            Start = DateTimeEvent(2026, 1, 8, 9),
            End = DateTimeEvent(2026, 1, 8, 10),
            Status = "confirmed",
            Reminders = new Event.RemindersData
            {
                UseDefault = false,
                Overrides =
                [
                    new EventReminder { Method = "popup", Minutes = 30 },
                    new EventReminder { Method = "popup", Minutes = 10 }
                ]
            }
        });
        var service = new GoogleCalendarSyncService(repository, api);

        await service.SyncAsync(settings);

        var stored = (await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 1, 8, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 9, 0, 0, 0, TimeSpan.Zero))).Single();
        Assert.Equal(10, stored.ReminderMinutesBeforeStart);
        Assert.Equal([10, 30], stored.GoogleReminderMetadata!.PopupMinutes.Order().ToArray());
    }

    [Fact]
    public async Task SyncAsync_PreservesGoogleEmailOnlyReminderWithoutLocalAppReminder()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        api.UpsertRemote("work", new Event
        {
            Id = "remote-email",
            Summary = "email reminder",
            Start = DateTimeEvent(2026, 1, 8, 11),
            End = DateTimeEvent(2026, 1, 8, 12),
            Status = "confirmed",
            Reminders = new Event.RemindersData
            {
                UseDefault = false,
                Overrides = [new EventReminder { Method = "email", Minutes = 30 }]
            }
        });
        var service = new GoogleCalendarSyncService(repository, api);

        await service.SyncAsync(settings);

        var stored = (await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 1, 8, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 9, 0, 0, 0, TimeSpan.Zero))).Single();
        Assert.Null(stored.ReminderMinutesBeforeStart);
        Assert.Empty(stored.AppReminderMinutesBeforeStart);
        Assert.Equal([30], stored.GoogleEmailReminderMinutesBeforeStart);
        Assert.False(stored.IsAppReminderEnabled);
        Assert.True(stored.IsGoogleEmailReminderEnabled);
        Assert.True(stored.GoogleReminderMetadata!.HasEmailOnly);
        Assert.Equal([30], stored.GoogleReminderMetadata.EmailMinutes);
        Assert.Null(stored.GoogleReminderMetadata.AdoptedReminderMethod);
    }

    [Fact]
    public async Task SyncAsync_PreservesGoogleEmailOnlyReminderAsDiagnosticsWhenAdoptionDisabled()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.AdoptGoogleEmailRemindersAsLocalNotifications = false;
        api.UpsertRemote("work", new Event
        {
            Id = "remote-email",
            Summary = "email reminder",
            Start = DateTimeEvent(2026, 1, 8, 11),
            End = DateTimeEvent(2026, 1, 8, 12),
            Status = "confirmed",
            Reminders = new Event.RemindersData
            {
                UseDefault = false,
                Overrides = [new EventReminder { Method = "email", Minutes = 30 }]
            }
        });
        var service = new GoogleCalendarSyncService(repository, api);

        await service.SyncAsync(settings);

        var stored = (await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 1, 8, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 9, 0, 0, 0, TimeSpan.Zero))).Single();
        Assert.Null(stored.ReminderMinutesBeforeStart);
        Assert.Empty(stored.AppReminderMinutesBeforeStart);
        Assert.Equal([30], stored.GoogleEmailReminderMinutesBeforeStart);
        Assert.False(stored.IsAppReminderEnabled);
        Assert.True(stored.IsGoogleEmailReminderEnabled);
        Assert.True(stored.GoogleReminderMetadata!.HasEmailOnly);
        Assert.Equal([30], stored.GoogleReminderMetadata.EmailMinutes);
        Assert.Null(stored.GoogleReminderMetadata.AdoptedReminderMethod);
    }

    [Fact]
    public async Task SyncAsync_UsesGoogleDefaultPopupReminderWhenEventUsesDefaults()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        api.DefaultRemindersByCalendar["work"] =
        [
            new GoogleReminderOverride("email", 60),
            new GoogleReminderOverride("popup", 15)
        ];
        var settings = CreateSettings("work");
        api.UpsertRemote("work", new Event
        {
            Id = "remote-default",
            Summary = "default reminder",
            Start = DateTimeEvent(2026, 1, 8, 13),
            End = DateTimeEvent(2026, 1, 8, 14),
            Status = "confirmed",
            Reminders = new Event.RemindersData { UseDefault = true }
        });
        var service = new GoogleCalendarSyncService(repository, api);

        await service.SyncAsync(settings);

        var stored = (await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 1, 8, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 9, 0, 0, 0, TimeSpan.Zero))).Single();
        Assert.Equal(15, stored.ReminderMinutesBeforeStart);
        Assert.True(stored.GoogleReminderMetadata!.UseDefault);
        Assert.Equal([15], stored.GoogleReminderMetadata.DefaultPopupMinutes);
    }

    [Fact]
    public async Task SyncAsync_PushesLocalReminderWithSameEmailReminder()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "local reminder",
            Start = new DateTimeOffset(2026, 1, 8, 15, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 16, 0, 0, TimeSpan.Zero),
            ReminderMinutesBeforeStart = 10,
            IsAppReminderEnabled = true,
            IsGoogleEmailReminderEnabled = true
        };
        await repository.SaveEventAsync(local);
        var service = new GoogleCalendarSyncService(repository, api);

        await service.SyncAsync(settings);

        Assert.Empty(api.Operations);
        Assert.Single(await repository.LoadDirtyEventsAsync());
    }

    [Fact]
    public async Task SyncAsync_PushesNoReminderAsExplicitEmptyOverrides()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "local no reminder",
            Start = new DateTimeOffset(2026, 1, 8, 17, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 18, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(local);
        var service = new GoogleCalendarSyncService(repository, api);

        await service.SyncAsync(settings);

        Assert.Empty(api.Operations);
        Assert.Single(await repository.LoadDirtyEventsAsync());
    }

    [Fact]
    public async Task SyncAsync_PushesEmailOnlyReminderWhenAppReminderDisabled()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "local email only reminder",
            Start = new DateTimeOffset(2026, 1, 8, 17, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 18, 0, 0, TimeSpan.Zero),
            ReminderMinutesBeforeStart = 30,
            IsAppReminderEnabled = false,
            IsGoogleEmailReminderEnabled = true
        };
        await repository.SaveEventAsync(local);
        var service = new GoogleCalendarSyncService(repository, api);

        await service.SyncAsync(settings);

        Assert.Empty(api.Operations);
        Assert.Single(await repository.LoadDirtyEventsAsync());
    }

    [Fact]
    public async Task SyncAsync_PushesNoReminderAsExplicitEmptyOverridesEvenWhenEmailMetadataExists()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            Title = "local cleared email reminder",
            Start = new DateTimeOffset(2026, 1, 8, 17, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 18, 0, 0, TimeSpan.Zero),
            GoogleReminderMetadata = new GoogleReminderMetadata
            {
                EmailMinutes = [30]
            }
        };
        await repository.SaveEventAsync(local);
        var service = new GoogleCalendarSyncService(repository, api);

        await service.SyncAsync(settings);

        Assert.Empty(api.Operations);
        Assert.Single(await repository.LoadDirtyEventsAsync());
    }

    [Fact]
    public async Task RefreshReminderMetadataAsync_UpdatesGoogleReminderMetadataWithoutFullPull()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-reminder-refresh",
            Title = "refresh reminder",
            Start = new DateTimeOffset(2026, 1, 8, 19, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 20, 0, 0, TimeSpan.Zero)
        };
        await repository.UpsertSyncedEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-reminder-refresh",
            Summary = "refresh reminder",
            Start = DateTimeEvent(2026, 1, 8, 19),
            End = DateTimeEvent(2026, 1, 8, 20),
            Status = "confirmed",
            Reminders = new Event.RemindersData
            {
                UseDefault = false,
                Overrides = [new EventReminder { Method = "popup", Minutes = 20 }]
            }
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var updated = await service.RefreshReminderMetadataAsync(
            settings,
            new DateTimeOffset(2026, 1, 8, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 9, 0, 0, 0, TimeSpan.Zero));

        var stored = await repository.FindEventByGoogleEventIdAsync("work", "remote-reminder-refresh");
        Assert.Equal(1, updated);
        Assert.Equal(20, stored!.ReminderMinutesBeforeStart);
        Assert.Equal([20], stored.GoogleReminderMetadata!.PopupMinutes);
    }

    [Fact]
    public async Task RefreshReminderMetadataAsync_PreservesDirtyLocalReminderMinutes()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-dirty-reminder",
            Title = "dirty reminder",
            Start = new DateTimeOffset(2026, 1, 8, 21, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 22, 0, 0, TimeSpan.Zero),
            ReminderMinutesBeforeStart = 5
        };
        await repository.UpsertSyncedEventAsync(local);
        local.ReminderMinutesBeforeStart = 10;
        local.IsDirty = true;
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-dirty-reminder",
            Summary = "dirty reminder",
            Start = DateTimeEvent(2026, 1, 8, 21),
            End = DateTimeEvent(2026, 1, 8, 22),
            Status = "confirmed",
            Reminders = new Event.RemindersData
            {
                UseDefault = false,
                Overrides = [new EventReminder { Method = "popup", Minutes = 30 }]
            }
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var updated = await service.RefreshReminderMetadataAsync(
            settings,
            new DateTimeOffset(2026, 1, 8, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 9, 0, 0, 0, TimeSpan.Zero));

        var stored = await repository.FindEventByGoogleEventIdAsync("work", "remote-dirty-reminder");
        Assert.Equal(1, updated);
        Assert.True(stored!.IsDirty);
        Assert.Equal(10, stored.ReminderMinutesBeforeStart);
        Assert.Equal([30], stored.GoogleReminderMetadata!.PopupMinutes);
    }

    [Fact]
    public async Task RefreshReminderMetadataAsync_UpsertsMissingRemoteEvents()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        api.UpsertRemote("work", new Event
        {
            Id = "remote-reminder-new",
            Summary = "remote reminder new",
            Start = DateTimeEvent(2026, 1, 8, 19),
            End = DateTimeEvent(2026, 1, 8, 20),
            Status = "confirmed",
            Reminders = new Event.RemindersData
            {
                UseDefault = false,
                Overrides = [new EventReminder { Method = "popup", Minutes = 15 }]
            }
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var updated = await service.RefreshReminderMetadataAsync(
            settings,
            new DateTimeOffset(2026, 1, 8, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 9, 0, 0, 0, TimeSpan.Zero));

        var stored = await repository.FindEventByGoogleEventIdAsync("work", "remote-reminder-new");
        Assert.Equal(1, updated);
        Assert.NotNull(stored);
        Assert.Equal("remote reminder new", stored.Title);
        Assert.False(stored.IsDirty);
        Assert.Equal(15, stored.ReminderMinutesBeforeStart);
        Assert.Equal([15], stored.GoogleReminderMetadata!.PopupMinutes);
    }

    [Fact]
    public async Task SyncDirtyEventsAsync_UpdatesDescriptionOnLinkedRemoteEvent()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-description-match",
            Title = "description retry target",
            Description = "remote description",
            Location = "room",
            Start = new DateTimeOffset(2026, 1, 8, 13, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 14, 0, 0, TimeSpan.Zero),
        };
        await repository.UpsertSyncedEventAsync(local);
        local.Description = "local description";
        local.IsDirty = true;
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-description-match",
            ETag = "description-match-etag",
            Summary = local.Title,
            Description = "remote description",
            Location = local.Location,
            Start = DateTimeEvent(2026, 1, 8, 13),
            End = DateTimeEvent(2026, 1, 8, 14),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var approval = await ConfirmPreviewAsync(service, settings, api);
        var result = await service.SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { local.Id }, previewApproval: approval);

        Assert.Equal(1, result.Pushed);
        Assert.DoesNotContain(api.Operations, item => item.StartsWith("insert:work:", StringComparison.Ordinal));
        Assert.Contains("update:work:remote-description-match", api.Operations);
        Assert.Equal("local description", api.EventsByCalendar["work"]["remote-description-match"].Description);
        var stored = (await repository.LoadEventsAsync(local.Start.AddDays(-1), local.End.AddDays(1))).Single();
        Assert.False(stored.IsDirty);
        Assert.Null(stored.DirtyFields);
        Assert.Equal("remote-description-match", stored.GoogleEventId);
    }

    [Fact]
    public async Task SyncDirtyEventsAsync_KeepsDescriptionDirtyWhenLinkedRemoteUpdateFails()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnUpdate = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-description-failure",
            Title = "failed description retry",
            Description = "remote description",
            Start = new DateTimeOffset(2026, 1, 8, 15, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 16, 0, 0, TimeSpan.Zero),
        };
        await repository.UpsertSyncedEventAsync(local);
        local.Description = "local description";
        local.IsDirty = true;
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-description-failure",
            ETag = "description-failure-etag",
            Summary = local.Title,
            Description = "remote description",
            Start = DateTimeEvent(2026, 1, 8, 15),
            End = DateTimeEvent(2026, 1, 8, 16),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var approval = await ConfirmPreviewAsync(service, settings, api);
        var result = await service.SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { local.Id }, previewApproval: approval);

        Assert.Equal(1, result.Failed);
        Assert.DoesNotContain(api.Operations, item => item.StartsWith("insert:work:", StringComparison.Ordinal));
        var dirty = Assert.Single(await repository.LoadDirtyEventsAsync(), item => item.Id == local.Id);
        Assert.True(dirty.IsDirty);
        Assert.Equal("Description", dirty.DirtyFields);
        Assert.Equal("remote-description-failure", dirty.GoogleEventId);
    }

    [Fact]
    public async Task DiscardLocalChangesAsync_DeletesLocalNewAndRestoresRemoteLinkedDirtyEvent()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var localNew = new CalendarEvent
        {
            CalendarId = "work",
            Title = "local new",
            Start = new DateTimeOffset(2026, 1, 9, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 9, 10, 0, 0, TimeSpan.Zero)
        };
        var linkedDirty = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-restore",
            Title = "local dirty title",
            Start = new DateTimeOffset(2026, 1, 9, 11, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 9, 12, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(localNew);
        await repository.SaveEventAsync(linkedDirty);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-restore",
            Summary = "remote title",
            Start = DateTimeEvent(2026, 1, 9, 11),
            End = DateTimeEvent(2026, 1, 9, 12),
            Status = "confirmed"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var result = await service.DiscardLocalChangesAsync(settings, new HashSet<string>(StringComparer.Ordinal) { localNew.Id, linkedDirty.Id });

        Assert.Equal(1, result.Deleted);
        Assert.Equal(1, result.Pulled);
        var events = await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 1, 9, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero));
        Assert.DoesNotContain(events, item => item.Id == localNew.Id);
        var restored = Assert.Single(events, item => item.GoogleEventId == "remote-restore");
        Assert.Equal("remote title", restored.Title);
        Assert.False(restored.IsDirty);
    }

    [Fact]
    public async Task DiscardLocalChangesAsync_LeavesLinkedDirtyEventWhenRemoteCannotBeFetched()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var linkedDirty = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "missing",
            Title = "keep local",
            Start = new DateTimeOffset(2026, 1, 9, 11, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 9, 12, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(linkedDirty);
        var service = new GoogleCalendarSyncService(repository, api);

        var result = await service.DiscardLocalChangesAsync(settings, new HashSet<string>(StringComparer.Ordinal) { linkedDirty.Id });

        Assert.Equal(1, result.Failed);
        var stored = (await repository.LoadEventsAsync(linkedDirty.Start.AddDays(-1), linkedDirty.End.AddDays(1))).Single();
        Assert.Equal("keep local", stored.Title);
        Assert.True(stored.IsDirty);
        var diagnostics = await service.LoadDiagnosticsAsync(settings);
        Assert.Single(diagnostics.Failures);
    }

    [Fact]
    public async Task DiscardLocalChangesAsync_DoesNotOverwriteEditMadeWhileFetchingRemoteEvent()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-discard-race",
            Title = "old local title",
            Start = new DateTimeOffset(2026, 7, 6, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 7, 6, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-discard-race",
            Summary = "remote title",
            Start = DateTimeEvent(2026, 7, 6, 9),
            End = DateTimeEvent(2026, 7, 6, 10),
            Status = "confirmed"
        });
        var getStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueGet = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.GetStarted = getStarted;
        api.ContinueGet = continueGet;
        var service = new GoogleCalendarSyncService(repository, api);

        var discardTask = service.DiscardLocalChangesAsync(settings, new HashSet<string>(StringComparer.Ordinal) { local.Id });
        await getStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var concurrentEdit = await repository.FindEventByIdAsync(local.Id);
        Assert.NotNull(concurrentEdit);
        concurrentEdit!.Title = "new concurrent edit";
        concurrentEdit.IsDirty = true;
        await repository.SaveEventAsync(concurrentEdit);
        continueGet.SetResult();
        var result = await discardTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, result.Failed);
        var stored = await repository.FindEventByIdAsync(local.Id);
        Assert.NotNull(stored);
        Assert.Equal("new concurrent edit", stored!.Title);
        Assert.True(stored.IsDirty);
    }

    [Fact]
    public async Task DiscardLocalChangesAsync_MarksCancelledNormalGoogleEventDeletedAndClean()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-cancelled-discard",
            Title = "local edit",
            Start = new DateTimeOffset(2026, 7, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 7, 2, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-cancelled-discard",
            Summary = "remote cancel",
            Start = DateTimeEvent(2026, 7, 2, 9),
            End = DateTimeEvent(2026, 7, 2, 10),
            Status = "cancelled"
        });
        var service = new GoogleCalendarSyncService(repository, api);

        await service.DiscardLocalChangesAsync(settings, new HashSet<string>(StringComparer.Ordinal) { local.Id });

        var stored = await repository.FindEventByIdAsync(local.Id);
        Assert.NotNull(stored);
        Assert.True(stored!.IsDeleted);
        Assert.False(stored.IsDirty);
    }

    [Fact]
    public async Task DiscardLocalChangesAsync_SparseCancelledNormalEventPreservesLocalFields()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        var start = new DateTimeOffset(2026, 7, 5, 9, 0, 0, TimeSpan.Zero);
        var local = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-sparse-cancelled",
            Title = "keep local title",
            Description = "keep local description",
            Location = "keep local location",
            Start = start,
            End = start.AddHours(1),
            IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event { Id = "remote-sparse-cancelled", Status = "cancelled" });
        var service = new GoogleCalendarSyncService(repository, api);

        await service.DiscardLocalChangesAsync(settings, new HashSet<string>(StringComparer.Ordinal) { local.Id });

        var stored = await repository.FindEventByIdAsync(local.Id);
        Assert.NotNull(stored);
        Assert.True(stored!.IsDeleted);
        Assert.False(stored.IsDirty);
        Assert.Equal("keep local title", stored.Title);
        Assert.Equal("keep local description", stored.Description);
        Assert.Equal("keep local location", stored.Location);
        Assert.Equal(start, stored.Start);
    }

    [Fact]
    public async Task DiscardLocalChangesAsync_PreservesFailureDiagnosticsForUnselectedDirtyItems()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.EnableSyncDiagnostics = true;
        var selected = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-selected",
            Title = "selected discard",
            Start = new DateTimeOffset(2026, 1, 9, 11, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 9, 12, 0, 0, TimeSpan.Zero)
        };
        var untouched = new CalendarEvent
        {
            CalendarId = "work",
            GoogleEventId = "remote-untouched",
            Title = "untouched discard",
            Start = new DateTimeOffset(2026, 1, 9, 13, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 9, 14, 0, 0, TimeSpan.Zero)
        };
        await repository.SaveEventAsync(selected);
        await repository.SaveEventAsync(untouched);
        var service = new GoogleCalendarSyncService(repository, api);
        await service.DiscardLocalChangesAsync(settings, new HashSet<string>(StringComparer.Ordinal) { selected.Id, untouched.Id });
        Assert.Equal(2, (await service.LoadDiagnosticsAsync(settings)).Failures.Count);
        api.UpsertRemote("work", new Event
        {
            Id = "remote-selected",
            Summary = "remote selected",
            Start = DateTimeEvent(2026, 1, 9, 11),
            End = DateTimeEvent(2026, 1, 9, 12),
            Status = "confirmed"
        });

        var result = await service.DiscardLocalChangesAsync(settings, new HashSet<string>(StringComparer.Ordinal) { selected.Id });
        var diagnostics = await service.LoadDiagnosticsAsync(settings);

        Assert.Equal(1, result.Pulled);
        Assert.Equal(0, result.Failed);
        var failure = Assert.Single(diagnostics.Failures);
        Assert.Equal(untouched.Id, failure.LocalId);
        Assert.Equal("(予定内容は診断に記録しません)", failure.Title);
        var dirty = Assert.Single(diagnostics.DirtyItems);
        Assert.Equal(untouched.Id, dirty.LocalId);
        Assert.NotNull(dirty.FailureReason);
        Assert.Null(dirty.ErrorMessage);
    }

    [Fact]
    public async Task PreviewAndDiagnosticsIncludeDirtyCalendarsOutsideConfiguredCalendars()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("primary");
        await repository.SaveEventAsync(new CalendarEvent
        {
            CalendarId = "team",
            Title = "dirty team",
            Start = new DateTimeOffset(2026, 1, 8, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 8, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var preview = await service.PreviewAsync(settings);
        var diagnostics = await service.LoadDiagnosticsAsync(settings);

        Assert.Contains(preview.Calendars, item => item.CalendarId == "team" && item.DirtyCount == 1);
        Assert.Contains(preview.ErrorItems, item => item.CalendarId == "team" && item.Title == "新規登録の確認待ち");
        Assert.Contains(diagnostics.Calendars, item => item.CalendarId == "team" && item.DirtyCount == 1);
        Assert.Contains(diagnostics.DirtyItems, item => item.CalendarId == "team" && item.Title == "dirty team" && item.Kind == "予定" && item.Operation == "作成");
    }

    [Fact]
    public async Task LoadDiagnosticsAsync_IncludesDirtyScheduleTodoAndDeleteTombstone()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("primary");
        await repository.SaveEventAsync(new CalendarEvent
        {
            CalendarId = "primary",
            Title = "dirty schedule",
            Start = new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 10, 10, 0, 0, TimeSpan.Zero),
            IsDirty = true
        });
        await repository.SaveEventAsync(new CalendarEvent
        {
            CalendarId = "primary",
            Title = "dirty todo",
            Description = "#todoA0%",
            Start = new DateTimeOffset(2026, 1, 11, 0, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 12, 0, 0, 0, TimeSpan.Zero),
            IsAllDay = true,
            IsDirty = true
        });
        await repository.SaveEventAsync(new CalendarEvent
        {
            CalendarId = "primary",
            GoogleEventId = "remote-delete",
            Title = "delete tombstone",
            Start = new DateTimeOffset(2026, 1, 12, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 12, 10, 0, 0, TimeSpan.Zero),
            IsDeleted = true,
            IsDirty = true
        });
        var service = new GoogleCalendarSyncService(repository, api);

        var diagnostics = await service.LoadDiagnosticsAsync(settings);

        Assert.Contains(diagnostics.DirtyItems, item => item.Title == "dirty schedule" && item.Kind == "予定" && item.Operation == "作成");
        Assert.Contains(diagnostics.DirtyItems, item => item.Title == "dirty todo" && item.Kind == "ToDo" && item.Operation == "作成");
        Assert.Contains(diagnostics.DirtyItems, item => item.Title == "delete tombstone" && item.Operation == "削除" && item.GoogleEventId == "remote-delete");
    }

#if !CORE_RUNTIME_TESTS
    [Fact]
    public async Task MainViewModel_RerunsSyncWhenLocalChangeSyncIsRequestedDuringSync()
    {
        var repository = await CreateRepositoryAsync();
        var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new FakeGoogleCalendarApi
        {
            ListStarted = listStarted,
            ContinueList = continueList
        };
        var settings = CreateSettings("primary");
        settings.SyncAfterLocalChange = true;
        await repository.SaveSettingsAsync(settings);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository, api)));
        await viewModel.InitializeAsync();

        var manualSync = viewModel.SynchronizeManuallyWithPreviewAsync();
        await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await viewModel.SaveTodoAsync(new DateTime(2026, 1, 9), "A", 0, "queued local change", null);
        continueList.SetResult();
        await manualSync.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains(api.Operations, item => item.StartsWith("insert:owner@example.test:", StringComparison.Ordinal));
        var stored = (await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 1, 9, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero))).Single();
        Assert.False(stored.IsDirty);
        Assert.NotNull(stored.GoogleEventId);
    }
#endif

#if !CORE_RUNTIME_TESTS
    [Fact]
    public async Task MainViewModel_DoesNotOverwriteCompletedSyncWhenSettingsPersistenceFails()
    {
        var repository = await CreateRepositoryAsync();
        var settings = CreateSettings("primary");
        settings.EnableSyncDiagnostics = true;
        await repository.SaveSettingsAsync(settings);
        var viewModel = Track(new MainViewModel(repository,
            new GoogleCalendarSyncService(repository, new FakeGoogleCalendarApi())));
        await viewModel.InitializeAsync();

        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                     { DataSource = repository.DatabasePath }.ToString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TRIGGER fail_app_settings_save
                BEFORE INSERT ON settings
                WHEN NEW.key = 'app'
                     AND json_extract(NEW.value, '$.LastManualSyncAt') IS NOT NULL
                BEGIN SELECT RAISE(ABORT, 'synthetic settings persistence failure'); END;
                """;
            await command.ExecuteNonQueryAsync();
        }

        var result = await viewModel.SynchronizeManuallyWithPreviewAsync();

        Assert.NotNull(result);
        Assert.Equal(0, result!.Failed);
        Assert.Contains("同期は完了しましたが", viewModel.Status, StringComparison.Ordinal);
        Assert.Equal(viewModel.Status, viewModel.SyncPostCompletionWarningText);
        Assert.DoesNotContain("同期に失敗しました", viewModel.Status, StringComparison.Ordinal);
        var lastResultJson = await repository.LoadSettingValueAsync("sync:last-result");
        Assert.NotNull(lastResultJson);
        var persistedResult = JsonSerializer.Deserialize<SyncResult>(lastResultJson!);
        Assert.NotNull(persistedResult);
        Assert.Equal(0, persistedResult!.Failed);
    }

    [Fact]
    public async Task MainViewModel_ExposesPostSyncRefreshFailureAsWarning()
    {
        var repository = await CreateRepositoryAsync();
        await repository.SaveSettingsAsync(CreateSettings("primary"));
        var viewModel = Track(new MainViewModel(repository,
            new GoogleCalendarSyncService(repository, new FakeGoogleCalendarApi())));
        await viewModel.InitializeAsync();
        viewModel.BeforeLoadCalendarSnapshotAsync = (_, _) =>
            Task.FromException(new IOException("synthetic private refresh failure"));

        var result = await viewModel.SynchronizeManuallyWithPreviewAsync();

        Assert.NotNull(result);
        Assert.Equal(0, result!.Failed);
        Assert.Contains("同期は完了しましたが", viewModel.SyncPostCompletionWarningText, StringComparison.Ordinal);
        Assert.Contains("カレンダー再読み込みに失敗", viewModel.SyncPostCompletionWarningText, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic private refresh failure", viewModel.SyncPostCompletionWarningText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MainViewModel_SyncUsesSettingsSnapshotWhenCalendarSelectionChangesDuringRemoteCall()
    {
        var repository = await CreateRepositoryAsync();
        var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new FakeGoogleCalendarApi
        {
            ListStarted = listStarted,
            ContinueList = continueList
        };
        api.UpsertRemote("primary", new Event
        {
            Id = "remote-primary",
            Summary = "primary calendar event",
            Start = DateTimeEvent(2026, 1, 9, 9),
            End = DateTimeEvent(2026, 1, 9, 10),
            Status = "confirmed"
        });
        api.UpsertRemote("other", new Event
        {
            Id = "remote-other",
            Summary = "other calendar event",
            Start = DateTimeEvent(2026, 1, 9, 9),
            End = DateTimeEvent(2026, 1, 9, 10),
            Status = "confirmed"
        });
        await repository.SaveSettingsAsync(CreateSettings("primary"));
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository, api)));
        await viewModel.InitializeAsync();
        api.ListRequests.Clear();

        var sync = viewModel.SynchronizeManuallyAsync();
        await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        foreach (var calendar in viewModel.AvailableCalendars)
        {
            calendar.IsSelected = calendar.Id == "other";
        }
        await viewModel.ApplyCalendarSelectionAsync();
        continueList.SetResult();
        await sync.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains(api.ListRequests, request => request.CalendarId == "primary");
        Assert.DoesNotContain(api.ListRequests, request => request.CalendarId == "other");
    }
#endif

#if !CORE_RUNTIME_TESTS
    [Fact]
    public async Task MainViewModel_ShowsCalendarReloadingStatusAfterSyncBeforeRefresh()
    {
        var repository = await CreateRepositoryAsync();
        await repository.SaveSettingsAsync(CreateSettings("primary"));
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository, new FakeGoogleCalendarApi())));
        await viewModel.InitializeAsync();
        var observedStatus = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.BeforeLoadCalendarSnapshotAsync = (_, _) =>
        {
            if (viewModel.Status == "カレンダー再読み込み中...")
            {
                observedStatus.TrySetResult(viewModel.Status);
            }

            return Task.CompletedTask;
        };

        await viewModel.SynchronizeManuallyAsync();

        Assert.Equal("カレンダー再読み込み中...", await observedStatus.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }
#endif

#if !CORE_RUNTIME_TESTS
    [Fact]
    public async Task MainViewModel_ManualSyncRefreshesGoogleReminderMetadataAfterSync()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        api.UpsertRemote("primary", new Event
        {
            Id = "remote-manual-reminder-refresh",
            Summary = "manual reminder refresh",
            Start = DateTimeEvent(2026, 1, 8, 19),
            End = DateTimeEvent(2026, 1, 8, 20),
            Status = "confirmed",
            Reminders = new Event.RemindersData
            {
                UseDefault = false,
                Overrides = [new EventReminder { Method = "popup", Minutes = 25 }]
            }
        });
        await repository.SaveSettingsAsync(CreateSettings("primary"));
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository, api)));
        await viewModel.InitializeAsync();

        await viewModel.SynchronizeManuallyAsync();

        Assert.Contains(api.ListRequests, request =>
            request.CalendarId == "primary"
            && request.TimeMax is not null
            && request.ShowDeleted == false);
        Assert.Contains("Google通知設定再取得", viewModel.Status);
        Assert.Contains("1", viewModel.Status);
    }
#endif

#if !CORE_RUNTIME_TESTS
    [Fact]
    public async Task MainViewModel_AutomaticSyncDoesNotRefreshGoogleReminderMetadataEveryRun()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        api.UpsertRemote("primary", new Event
        {
            Id = "remote-auto-reminder-refresh",
            Summary = "auto reminder refresh",
            Start = DateTimeEvent(2026, 1, 8, 19),
            End = DateTimeEvent(2026, 1, 8, 20),
            Status = "confirmed",
            Reminders = new Event.RemindersData
            {
                UseDefault = false,
                Overrides = [new EventReminder { Method = "popup", Minutes = 25 }]
            }
        });
        var settings = CreateSettings("primary");
        settings.AutomaticSyncIntervalMinutes = 30;
        settings.LastAutomaticSyncAt = DateTimeOffset.Now.AddMinutes(-31);
        await repository.SaveSettingsAsync(settings);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository, api)));
        await viewModel.InitializeAsync();
        api.ListRequests.Clear();

        await viewModel.RunAutomaticSyncIfDueAsync();

        Assert.DoesNotContain(api.ListRequests, request =>
            request.CalendarId == "primary"
            && request.TimeMax is not null
            && request.ShowDeleted == false);
    }
#endif

#if !CORE_RUNTIME_TESTS
    [Fact]
    public async Task MainViewModel_ManualSyncRequestedDuringAutomaticSyncRerunsWithReminderRefresh()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        api.UpsertRemote("primary", new Event
        {
            Id = "remote-pending-manual-refresh",
            Summary = "pending manual reminder refresh",
            Start = DateTimeEvent(2026, 1, 8, 19),
            End = DateTimeEvent(2026, 1, 8, 20),
            Status = "confirmed",
            Reminders = new Event.RemindersData
            {
                UseDefault = false,
                Overrides = [new EventReminder { Method = "popup", Minutes = 25 }]
            }
        });
        var settings = CreateSettings("primary");
        settings.AutomaticSyncIntervalMinutes = 30;
        settings.LastAutomaticSyncAt = DateTimeOffset.Now.AddMinutes(-31);
        await repository.SaveSettingsAsync(settings);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository, api)));
        await viewModel.InitializeAsync();
        api.ListRequests.Clear();
        var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.ListStarted = listStarted;
        api.ContinueList = continueList;

        var automaticSync = viewModel.RunAutomaticSyncIfDueAsync();
        await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var manualResult = await viewModel.SynchronizeManuallyAsync();
        continueList.SetResult();
        await automaticSync.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(manualResult);
        Assert.Contains(api.ListRequests, request =>
            request.CalendarId == "primary"
            && request.TimeMax is not null
            && request.ShowDeleted == false);
    }
#endif

    [Fact]
    public async Task SyncAsync_DeletedNormalEvent_UsesConditionalDeleteWithLastKnownEtag()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "delete-normal", CalendarId = "work", GoogleEventId = "remote-delete-normal",
            Title = "synthetic", Start = new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero), IsDirty = true,
            IsDeleted = true, DirtyFields = "IsDeleted", LastSyncedGoogleEtag = "\"local-etag\""
        };
        await repository.SaveEventAsync(local);
        Assert.Contains(await repository.LoadDirtyEventsAsync(), item => item.Id == local.Id);
        api.UpsertRemote("work", new Event { Id = local.GoogleEventId, ETag = "\"local-etag\"", Summary = local.Title,
            Start = new EventDateTime { DateTimeDateTimeOffset = local.Start }, End = new EventDateTime { DateTimeDateTimeOffset = local.End } });

        var result = await new GoogleCalendarSyncService(repository, api).SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { "delete-normal" });

        Assert.Equal(1, result.Deleted);
        Assert.Equal("\"local-etag\"", Assert.Single(api.ConditionalDeleteEtags));
        Assert.False((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
    }

    [Fact]
    public async Task SyncAsync_DeletedEventWithoutEtag_HoldsLocalTombstone()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "delete-no-etag", CalendarId = "work", GoogleEventId = "remote-delete-no-etag",
            Title = "synthetic", Start = new DateTimeOffset(2026, 8, 2, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 2, 10, 0, 0, TimeSpan.Zero), IsDirty = true,
            IsDeleted = true, DirtyFields = "IsDeleted"
        };
        await repository.SaveEventAsync(local);
        api.PreserveMissingRemoteEtags = true;
        api.UpsertRemote("work", new Event { Id = local.GoogleEventId, ETag = null, Summary = local.Title,
            Start = new EventDateTime { DateTimeDateTimeOffset = local.Start }, End = new EventDateTime { DateTimeDateTimeOffset = local.End } });

        var result = await new GoogleCalendarSyncService(repository, api).SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { "delete-no-etag" });

        Assert.Equal(0, result.Failed);
        Assert.Equal(1, result.Skipped);
        Assert.Empty(api.ConditionalDeleteEtags);
        Assert.Contains("remote-delete-no-etag", api.EventsByCalendar["work"].Keys);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
    }

    [Fact]
    public async Task SyncAsync_ConditionalDeletePreconditionFailure_KeepsLocalTombstone()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnConditionalDelete = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "delete-precondition", CalendarId = "work", GoogleEventId = "remote-delete-precondition",
            Title = "synthetic", Start = new DateTimeOffset(2026, 8, 3, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.Zero), IsDirty = true,
            IsDeleted = true, DirtyFields = "IsDeleted", LastSyncedGoogleEtag = "old-etag"
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event { Id = local.GoogleEventId, ETag = "new-etag", Summary = local.Title,
            Start = new EventDateTime { DateTimeDateTimeOffset = local.Start }, End = new EventDateTime { DateTimeDateTimeOffset = local.End } });

        var service = new GoogleCalendarSyncService(repository, api);
        var approval = await ConfirmPreviewAsync(service, settings, api);
        var result = await service.SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { "delete-precondition" }, previewApproval: approval);

        Assert.Equal(1, result.Failed);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(1, result.Conflicts);
        Assert.Single(api.ConditionalDeleteEtags);
        Assert.Contains("remote-delete-precondition", api.EventsByCalendar["work"].Keys);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
    }

    [Fact]
    public async Task SyncDirtyEventsAsync_UpdateWithoutEtag_HoldsLocalEdit()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { PreserveMissingRemoteEtags = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "update-no-etag", CalendarId = "work", GoogleEventId = "remote-update-no-etag",
            Title = "local edit", Start = new DateTimeOffset(2026, 8, 5, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 5, 10, 0, 0, TimeSpan.Zero), IsDirty = true
        };
        await repository.SaveEventAsync(local);
        api.UpsertRemote("work", new Event { Id = local.GoogleEventId, ETag = null, Summary = "remote title",
            Start = new EventDateTime { DateTimeDateTimeOffset = local.Start }, End = new EventDateTime { DateTimeDateTimeOffset = local.End } });

        var result = await new GoogleCalendarSyncService(repository, api).SyncDirtyEventsAsync(
            settings, new HashSet<string>(StringComparer.Ordinal) { local.Id });

        Assert.Equal(0, result.Failed);
        Assert.Equal(1, result.Skipped);
        Assert.DoesNotContain(api.Operations, operation => operation.StartsWith("update:", StringComparison.Ordinal));
        Assert.Equal("local edit", (await repository.FindEventByIdAsync(local.Id))!.Title);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
    }

    [Fact]
    public async Task SyncAsync_ConditionalDeleteNotFound_KeepsLocalTombstoneAndSyncToken()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi { ThrowOnConditionalDeleteNotFound = true };
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var local = new CalendarEvent
        {
            Id = "delete-not-found", CalendarId = "work", GoogleEventId = "remote-delete-not-found",
            Title = "synthetic", Start = new DateTimeOffset(2026, 8, 6, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 6, 10, 0, 0, TimeSpan.Zero), IsDirty = true,
            IsDeleted = true, DirtyFields = "IsDeleted", LastSyncedGoogleEtag = "delete-etag"
        };
        await repository.SaveEventAsync(local);
        await repository.SaveSyncTokenAsync("work", "delete-token");

        var result = await new GoogleCalendarSyncService(repository, api).SyncAsync(settings);

        Assert.Equal(1, result.Failed);
        Assert.Equal(0, result.Deleted);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDirty);
        Assert.True((await repository.FindEventByIdAsync(local.Id))!.IsDeleted);
        Assert.Equal("delete-token", await repository.GetSyncTokenAsync("work"));
    }

    [Fact]
    public async Task SyncAsync_DeletedRecurrenceException_UsesConditionalDelete()
    {
        var repository = await CreateRepositoryAsync();
        var api = new FakeGoogleCalendarApi();
        var settings = CreateSettings("work");
        settings.SyncConflictPolicy = SyncConflictPolicy.PreferLocal;
        var parent = new CalendarEvent
        {
            Id = "series-parent", CalendarId = "work", GoogleEventId = "remote-series", Title = "series",
            Start = new DateTimeOffset(2026, 8, 4, 9, 0, 0, TimeSpan.Zero), End = new DateTimeOffset(2026, 8, 4, 10, 0, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]", IsDirty = false
        };
        await repository.SaveEventAsync(parent);
        var exception = new CalendarEvent
        {
            Id = "series-exception", CalendarId = "work", GoogleEventId = "remote-series-instance", Title = "series",
            Start = parent.Start.AddDays(1), End = parent.End.AddDays(1), RecurringParentId = parent.Id,
            RecurringEventId = parent.GoogleEventId, IsRecurrenceException = true, OriginalStart = parent.Start.AddDays(1),
            IsDirty = true, IsDeleted = true, DirtyFields = "IsDeleted", LastSyncedGoogleEtag = "instance-etag"
        };
        await repository.SaveEventAsync(exception);
        api.UpsertRemote("work", new Event { Id = exception.GoogleEventId, ETag = "instance-etag", Summary = exception.Title,
            RecurringEventId = parent.GoogleEventId, OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = exception.OriginalStart },
            Start = new EventDateTime { DateTimeDateTimeOffset = exception.Start }, End = new EventDateTime { DateTimeDateTimeOffset = exception.End } });

        var result = await new GoogleCalendarSyncService(repository, api).SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { "series-exception" });

        Assert.Equal(1, result.Deleted);
        Assert.Equal("instance-etag", Assert.Single(api.ConditionalDeleteEtags));
        Assert.False((await repository.FindEventByIdAsync(exception.Id))!.IsDirty);
    }

    private async Task<CalendarRepository> CreateRepositoryAsync()
    {
        var repository = new CalendarRepository(Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        return repository;
    }

    private static CalendarEvent CreateEventForStableCreate(string id, string title) => new()
    {
        Id = id,
        CalendarId = "work",
        Title = title,
        Start = new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.Zero),
        End = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero)
    };

    private AppSettings CreateSettings(params string[] calendarIds)
    {
        var jsonPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(jsonPath, "{}");
        return new AppSettings
        {
            OAuthClientJsonPath = jsonPath,
            VisibleCalendarIds = calendarIds.ToList(),
            ActiveCalendarId = calendarIds.FirstOrDefault() ?? GoogleCalendarDefaults.PrimaryCalendarId,
            SyncConflictPolicy = SyncConflictPolicy.SkipLocalDirty,
            GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(Guid.NewGuid().ToString("N"), "owner@example.test", DateTimeOffset.UtcNow)
        };
    }

    private static async Task<SyncPreviewApproval> ConfirmPreviewAsync(
        GoogleCalendarSyncService service,
        AppSettings settings,
        FakeGoogleCalendarApi api)
    {
        var preview = await service.PreviewAsync(settings);
        RearmPreviewEvents(preview, api);
        return preview.CreateApproval();
    }

    private static void RearmPreviewEvents(SyncPreview preview, FakeGoogleCalendarApi api)
    {
        foreach (var item in preview.PushItems
                     .Concat(preview.PullItems)
                     .Concat(preview.DeleteItems)
                     .Concat(preview.ConflictItems)
                     .Where(item => !string.IsNullOrWhiteSpace(item.GoogleEventId)))
        {
            api.ChangedRemoteKeys.Add($"{item.CalendarId}:{item.GoogleEventId}");
        }
    }

    private static EventDateTime DateTimeEvent(int year, int month, int day, int hour)
    {
        return new EventDateTime { DateTimeDateTimeOffset = new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero) };
    }

    public class MutatingSyncRepositoryProxy : DispatchProxy
    {
        public ICalendarSyncRepository Inner { get; set; } = null!;
        public string MutateLocalEventId { get; set; } = string.Empty;
        private int _didMutate;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null) throw new ArgumentNullException(nameof(targetMethod));
            var result = targetMethod.Invoke(Inner, args);
            if (targetMethod.Name == nameof(ICalendarSyncRepository.FindSyncEventSnapshotAsync)
                && result is Task<SyncEventSnapshot?> snapshotTask)
            {
                return MutateAfterSnapshotReadAsync(snapshotTask);
            }

            return result;
        }

        private async Task<SyncEventSnapshot?> MutateAfterSnapshotReadAsync(Task<SyncEventSnapshot?> snapshotTask)
        {
            var snapshot = await snapshotTask;
            if (Interlocked.Exchange(ref _didMutate, 1) == 0)
            {
                var current = await Inner.FindEventByIdAsync(MutateLocalEventId)
                    ?? throw new InvalidOperationException("The synthetic local event disappeared during the test.");
                current.Title = "Latest concurrent title";
                current.IsDirty = true;
                current.DirtyFields = "Title";
                await Inner.SaveEventAsync(current);
            }

            return snapshot;
        }
    }

    private sealed class FakeGoogleCalendarApi : IGoogleCalendarApi, IConditionalGoogleCalendarClient
    {
        private int _nextId = 1;
        private int _nextEtag = 1;

        public Dictionary<string, Dictionary<string, Event>> EventsByCalendar { get; } = new(StringComparer.Ordinal);
        public string PrimaryCalendarId { get; set; } = "owner@example.test";
        public string? OAuthClientId { get; set; }
        public HashSet<string> ChangedRemoteKeys { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ExcludedListEventIds { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, IReadOnlyList<GoogleReminderOverride>> DefaultRemindersByCalendar { get; } = new(StringComparer.Ordinal);
        public List<string> Operations { get; } = [];
        public List<GoogleEventListRequest> ListRequests { get; } = [];
        public HashSet<string> FailedInsertTitles { get; } = new(StringComparer.Ordinal);
        public HashSet<string> FailedConditionalUpdateEventIds { get; } = new(StringComparer.Ordinal);
        public bool ThrowOnInsert { get; set; }
        public bool ThrowConflictOnInsert { get; set; }
        public bool ThrowAfterInsertCommit { get; set; }
        public int InsertAttempts { get; private set; }
        public Func<Task>? AfterRemoteUpdate { get; set; }
        public bool ThrowOnUpdate { get; set; }
        public bool ThrowOnUpdateNotFound { get; set; }
        public bool ThrowOnConditionalUpdate { get; set; }
        public bool ThrowOnConditionalDelete { get; set; }
        public bool ThrowOnConditionalDeleteNotFound { get; set; }
        public bool ThrowOnGetNotFound { get; set; }
        public bool PreserveMissingRemoteEtags { get; set; }
        public List<string> ConditionalDeleteEtags { get; } = [];
        public List<(string CalendarId, string EventId, string ETag)> ConditionalUpdateAttempts { get; } = [];
        public bool ThrowOnGet { get; set; }
        public int GetFailuresRemaining { get; set; }
        public bool ThrowOnList { get; set; }
        public bool HonorInitialFullTimeMin { get; set; }
        public int PageSize { get; set; } = int.MaxValue;
        public HashSet<string> StaleSyncTokens { get; } = new(StringComparer.Ordinal);
        public TaskCompletionSource? ListStarted { get; set; }
        public TaskCompletionSource? ContinueList { get; set; }
        public TaskCompletionSource? GetStarted { get; set; }
        public TaskCompletionSource? ContinueGet { get; set; }
        public TaskCompletionSource? InsertStarted { get; set; }
        public TaskCompletionSource? ContinueInsert { get; set; }

        public Task<IGoogleCalendarClient> CreateClientAsync(string clientJsonPath, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IGoogleCalendarClient>(this);
        }

        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyDictionary<string, EventDisplayColors>>(DefaultEventColorPalette.All);
        }

        public Task ClearTokensAsync() => Task.CompletedTask;

        public Task<IReadOnlyList<GoogleCalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyList<GoogleCalendarInfo> calendars = EventsByCalendar.Keys
                .Union(DefaultRemindersByCalendar.Keys, StringComparer.Ordinal)
                .Select(id => new GoogleCalendarInfo(
                    id,
                    id,
                    DefaultRemindersByCalendar.TryGetValue(id, out var reminders) ? reminders : null))
                .ToArray();
            return Task.FromResult(calendars);
        }

        public Task<GoogleCalendarInfo> GetPrimaryCalendarAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new GoogleCalendarInfo(PrimaryCalendarId, "Synthetic primary", IsPrimary: true));

        public async Task<Event> InsertEventAsync(string calendarId, Event googleEvent, CancellationToken cancellationToken = default)
        {
            InsertAttempts++;
            InsertStarted?.TrySetResult();
            if (ContinueInsert is not null)
            {
                await ContinueInsert.Task.WaitAsync(cancellationToken);
            }
            if (ThrowConflictOnInsert)
            {
                throw new GoogleApiException("FakeGoogleCalendar", "stable event ID already exists")
                {
                    HttpStatusCode = System.Net.HttpStatusCode.Conflict
                };
            }

            if (ThrowOnInsert)
            {
                throw new InvalidOperationException("insert failed");
            }

            if (!string.IsNullOrWhiteSpace(googleEvent.Summary) && FailedInsertTitles.Contains(googleEvent.Summary))
            {
                throw new InvalidOperationException($"insert failed for {googleEvent.Summary}");
            }

            var copy = Clone(googleEvent);
            copy.Id ??= $"fake-{_nextId++}";
            copy.ETag = $"fake-etag-{_nextEtag++}";
            copy.Status ??= "confirmed";
            Calendar(calendarId)[copy.Id] = copy;
            Operations.Add($"insert:{calendarId}:{copy.Id}");
            if (ThrowAfterInsertCommit)
            {
                throw new IOException("synthetic response lost after server commit");
            }
            return Clone(copy);
        }

        public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken = default)
        {
            return UpdateEventAsync(calendarId, eventId, googleEvent, cancellationToken, null);
        }

        public async Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken, string? ifMatchETag)
        {
            if (!string.IsNullOrWhiteSpace(ifMatchETag))
            {
                ConditionalUpdateAttempts.Add((calendarId, eventId, ifMatchETag));
            }

            if (ThrowOnUpdateNotFound)
            {
                Calendar(calendarId).Remove(eventId);
                throw new GoogleApiException("FakeGoogleCalendar", "event not found after read")
                {
                    HttpStatusCode = System.Net.HttpStatusCode.NotFound
                };
            }

            if (ThrowOnConditionalUpdate && !string.IsNullOrWhiteSpace(ifMatchETag))
            {
                throw new InvalidOperationException("conditional update conflict");
            }

            if (!string.IsNullOrWhiteSpace(ifMatchETag) && FailedConditionalUpdateEventIds.Contains(eventId))
            {
                throw new GoogleApiException("FakeGoogleCalendar", "synthetic conditional update failure")
                {
                    HttpStatusCode = System.Net.HttpStatusCode.PreconditionFailed
                };
            }

            if (ThrowOnUpdate)
            {
                throw new InvalidOperationException("update failed");
            }

            var copy = Clone(googleEvent);
            copy.Id = eventId;
            copy.ETag = $"fake-etag-{_nextEtag++}";
            copy.Status ??= "confirmed";
            Calendar(calendarId)[eventId] = copy;
            Operations.Add($"update:{calendarId}:{eventId}");
            if (AfterRemoteUpdate is not null) await AfterRemoteUpdate();
            return Clone(copy);
        }

        public Task DeleteEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
        {
            Calendar(calendarId).Remove(eventId);
            Operations.Add($"delete:{calendarId}:{eventId}");
            return Task.CompletedTask;
        }

        public Task DeleteEventConditionallyAsync(string calendarId, string eventId, string ifMatchETag, CancellationToken cancellationToken = default)
        {
            ConditionalDeleteEtags.Add(ifMatchETag);
            if (ThrowOnConditionalDeleteNotFound)
            {
                throw new GoogleApiException("FakeGoogleCalendar", "event not found")
                {
                    HttpStatusCode = System.Net.HttpStatusCode.NotFound
                };
            }
            if (ThrowOnConditionalDelete)
            {
                throw new GoogleApiException("FakeGoogleCalendar", "etag does not match")
                {
                    HttpStatusCode = System.Net.HttpStatusCode.PreconditionFailed
                };
            }

            Calendar(calendarId).Remove(eventId);
            Operations.Add($"delete-if-match:{calendarId}:{eventId}");
            return Task.CompletedTask;
        }

        public async Task<Event> GetEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
        {
            Operations.Add($"get:{calendarId}:{eventId}");
            if (ThrowOnGet || GetFailuresRemaining-- > 0)
            {
                throw new InvalidOperationException("get failed");
            }

            if (ThrowOnGetNotFound || !Calendar(calendarId).TryGetValue(eventId, out var googleEvent))
            {
                throw new GoogleApiException("FakeGoogleCalendar", "event not found")
                {
                    HttpStatusCode = System.Net.HttpStatusCode.NotFound
                };
            }

            if (GetStarted is not null && ContinueGet is not null)
            {
                GetStarted.TrySetResult();
                await ContinueGet.Task.WaitAsync(cancellationToken);
            }

            return Clone(googleEvent);
        }

        public async Task<GoogleEventPage> ListEventsAsync(GoogleEventListRequest request, CancellationToken cancellationToken = default)
        {
            ListRequests.Add(request);
            Operations.Add($"list:{request.CalendarId}");
            if (ThrowOnList)
            {
                throw new InvalidOperationException("list failed");
            }

            if (!string.IsNullOrWhiteSpace(request.SyncToken) && StaleSyncTokens.Remove(request.SyncToken))
            {
                throw new GoogleApiException("FakeGoogleCalendar", "sync token expired")
                {
                    HttpStatusCode = System.Net.HttpStatusCode.Gone
                };
            }

            if (ListStarted is not null && ContinueList is not null)
            {
                var continueList = ContinueList;
                ListStarted.SetResult();
                ListStarted = null;
                ContinueList = null;
                await continueList.Task.WaitAsync(cancellationToken);
            }

            var events = string.IsNullOrWhiteSpace(request.SyncToken)
                ? Calendar(request.CalendarId).Values.Where(item => !ExcludedListEventIds.Contains(item.Id!)).Select(Clone).ToArray()
                : Calendar(request.CalendarId)
                    .Where(item => ChangedRemoteKeys.Contains($"{request.CalendarId}:{item.Key}"))
                    .Where(item => !ExcludedListEventIds.Contains(item.Key))
                    .Select(item => Clone(item.Value))
                    .ToArray();
            if (HonorInitialFullTimeMin && string.IsNullOrWhiteSpace(request.SyncToken) && request.TimeMin is { } timeMin)
            {
                events = events.Where(item => EventStart(item) >= timeMin).ToArray();
            }
            foreach (var googleEvent in events)
            {
                ChangedRemoteKeys.Remove($"{request.CalendarId}:{googleEvent.Id}");
            }
            var offset = int.TryParse(request.PageToken, out var parsedOffset) ? parsedOffset : 0;
            var pageEvents = events.Skip(offset).Take(PageSize).ToArray();
            var nextOffset = offset + pageEvents.Length;
            var nextPageToken = nextOffset < events.Length ? nextOffset.ToString() : null;
            return new GoogleEventPage(pageEvents, nextPageToken, nextPageToken is null ? $"token-{request.CalendarId}-{events.Length}" : null);
        }

        private static DateTimeOffset EventStart(Event googleEvent)
        {
            return googleEvent.Start?.DateTimeDateTimeOffset
                ?? DateTimeOffset.Parse(googleEvent.Start?.Date ?? throw new InvalidOperationException("Remote event has no start."));
        }

        public Task<IReadOnlyList<Event>> ListInstancesAsync(
            string calendarId,
            string recurringEventId,
            DateTimeOffset timeMin,
            DateTimeOffset timeMax,
            bool showDeleted,
            int maxResults,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<Event> events = Calendar(calendarId).Values
                .Where(item => item.RecurringEventId == recurringEventId)
                .Select(Clone)
                .ToArray();
            return Task.FromResult(events);
        }

        public void UpsertRemote(string calendarId, Event googleEvent)
        {
            if (string.IsNullOrWhiteSpace(googleEvent.Id))
            {
                throw new ArgumentException("Remote event must have an id.", nameof(googleEvent));
            }

            var copy = Clone(googleEvent);
            if (string.IsNullOrWhiteSpace(copy.ETag) && !PreserveMissingRemoteEtags)
            {
                copy.ETag = $"synthetic-etag:{googleEvent.Id}";
            }
            Calendar(calendarId)[googleEvent.Id] = copy;
            ChangedRemoteKeys.Add($"{calendarId}:{googleEvent.Id}");
        }

        private Dictionary<string, Event> Calendar(string calendarId)
        {
            if (!EventsByCalendar.TryGetValue(calendarId, out var events))
            {
                events = new Dictionary<string, Event>(StringComparer.Ordinal);
                EventsByCalendar[calendarId] = events;
            }

            return events;
        }

        private static Event Clone(Event source)
        {
            return new Event
            {
                Id = source.Id,
                ETag = source.ETag,
                Summary = source.Summary,
                Description = source.Description,
                Location = source.Location,
                Status = source.Status,
                ColorId = source.ColorId,
                Start = Clone(source.Start),
                End = Clone(source.End),
                OriginalStartTime = Clone(source.OriginalStartTime),
                RecurringEventId = source.RecurringEventId,
                Recurrence = source.Recurrence?.ToArray(),
                Visibility = source.Visibility,
                Transparency = source.Transparency,
                ConferenceData = source.ConferenceData,
                ExtendedProperties = source.ExtendedProperties,
                Attachments = source.Attachments?.ToArray(),
                Attendees = source.Attendees?
                    .Select(item => new EventAttendee { Email = item.Email, ResponseStatus = item.ResponseStatus })
                    .ToArray(),
                UpdatedDateTimeOffset = source.UpdatedDateTimeOffset,
                Reminders = source.Reminders is null
                    ? null
                    : new Event.RemindersData
                    {
                        UseDefault = source.Reminders.UseDefault,
                        Overrides = source.Reminders.Overrides?
                            .Select(item => new EventReminder { Method = item.Method, Minutes = item.Minutes })
                            .ToArray()
                    }
            };
        }

        private static EventDateTime? Clone(EventDateTime? source)
        {
            return source is null
                ? null
                : new EventDateTime
                {
                    Date = source.Date,
                    DateTimeDateTimeOffset = source.DateTimeDateTimeOffset,
                    TimeZone = source.TimeZone
                };
        }
    }
}
