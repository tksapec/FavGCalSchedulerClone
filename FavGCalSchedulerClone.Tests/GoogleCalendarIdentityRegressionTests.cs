using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;
using Google.Apis.Calendar.v3.Data;

namespace FavGCalSchedulerClone.Tests;

public sealed class GoogleCalendarIdentityRegressionTests
{
    [Fact]
    public async Task ConfirmGoogleCalendarBindingAsync_RequiresConsentForChangedClientIdAndPreservesBindingOnCancel()
    {
        var directory = CreateTestDirectory();
        MainViewModel? viewModel = null;
        try
        {
            var clientPath = Path.Combine(directory, "client_secret.json");
            await File.WriteAllTextAsync(clientPath, "{\"installed\":{\"client_id\":\"synthetic-client-a\"}}");
            var repository = await CreateRepositoryAsync(directory);
            var bindingId = Guid.NewGuid().ToString("N");
            await repository.SaveSettingsAsync(new AppSettings
            {
                OAuthClientJsonPath = clientPath,
                GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(
                    bindingId, "owner@example.test", DateTimeOffset.UtcNow)
                {
                    OAuthClientId = "synthetic-client-a"
                }
            });

            var api = new RecordingGoogleCalendarApi
            {
                ReadOAuthClientIdFromJson = true,
                PrimaryCalendarId = "owner@example.test"
            };
            viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository, api));
            await viewModel.InitializeAsync();
            var confirmationCalls = 0;
            Assert.True(await viewModel.ConfirmGoogleCalendarBindingAsync());
            Assert.Equal(0, confirmationCalls);

            await File.WriteAllTextAsync(clientPath, "{\"installed\":{\"client_id\":\"synthetic-client-b\"}}");
            viewModel.SetGoogleCalendarBindingConfirmation(_ =>
            {
                confirmationCalls++;
                return Task.FromResult(false);
            });

            Assert.False(await viewModel.ConfirmGoogleCalendarBindingAsync());
            var afterCancel = (await repository.LoadSettingsAsync()).GoogleCalendarSyncBinding!;
            Assert.Equal(1, confirmationCalls);
            Assert.Equal(bindingId, afterCancel.BindingId);
            Assert.Equal("synthetic-client-a", afterCancel.OAuthClientId);
            Assert.False(afterCancel.RequiresConfirmation);

            viewModel.SetGoogleCalendarBindingConfirmation(_ => Task.FromResult(true));
            Assert.True(await viewModel.ConfirmGoogleCalendarBindingAsync());
            var afterConfirm = (await repository.LoadSettingsAsync()).GoogleCalendarSyncBinding!;
            Assert.Equal(bindingId, afterConfirm.BindingId);
            Assert.Equal("owner@example.test", afterConfirm.PrimaryCalendarId);
            Assert.Equal("synthetic-client-b", afterConfirm.OAuthClientId);
            Assert.False(afterConfirm.RequiresConfirmation);

            api.DelayClientCreation = true;
            api.ResetConcurrencyCounters();
            await Task.WhenAll(
                viewModel.ConfirmGoogleCalendarBindingAsync(),
                viewModel.ConfirmGoogleCalendarBindingAsync());
            Assert.Equal(1, api.MaximumConcurrentClientCreations);
        }
        finally
        {
            if (viewModel is not null) await viewModel.StopAndDrainForShutdownAsync();
            DeleteTestDirectory(directory);
        }
    }

    [Fact]
    public async Task ConfirmGoogleCalendarBindingAsync_MissingOrCorruptClientLeavesBindingAndTokensAlone()
    {
        var directory = CreateTestDirectory();
        MainViewModel? viewModel = null;
        try
        {
            var clientPath = Path.Combine(directory, "client_secret.json");
            await File.WriteAllTextAsync(clientPath, "{\"installed\":{\"client_id\":\"synthetic-client-a\"}}");
            var repository = await CreateRepositoryAsync(directory);
            var binding = new GoogleCalendarSyncBinding(Guid.NewGuid().ToString("N"), "owner@example.test", DateTimeOffset.UtcNow)
            {
                OAuthClientId = "synthetic-client-a"
            };
            await repository.SaveSettingsAsync(new AppSettings
            {
                OAuthClientJsonPath = clientPath,
                GoogleCalendarSyncBinding = binding
            });
            var api = new RecordingGoogleCalendarApi { ReadOAuthClientIdFromJson = true };
            viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository, api));
            await viewModel.InitializeAsync();
            viewModel.SetGoogleCalendarBindingConfirmation(_ => Task.FromResult(true));

            File.Delete(clientPath);
            await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.ConfirmGoogleCalendarBindingAsync());
            await File.WriteAllTextAsync(clientPath, "{not-json");
            await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => viewModel.ConfirmGoogleCalendarBindingAsync());

            var unchangedBinding = (await repository.LoadSettingsAsync()).GoogleCalendarSyncBinding!;
            Assert.Equal(binding.BindingId, unchangedBinding.BindingId);
            Assert.Equal(binding.PrimaryCalendarId, unchangedBinding.PrimaryCalendarId);
            Assert.Equal(binding.OAuthClientId, unchangedBinding.OAuthClientId);
            Assert.Equal(binding.ConfirmedAtUtc, unchangedBinding.ConfirmedAtUtc);
            Assert.False(unchangedBinding.RequiresConfirmation);
            Assert.Equal(0, api.ClearTokensCallCount);
        }
        finally
        {
            if (viewModel is not null) await viewModel.StopAndDrainForShutdownAsync();
            DeleteTestDirectory(directory);
        }
    }

    [Fact]
    public void EventListSearchAndBulkTargetUseCalendarNamesForLabelsAndIdsForValues()
    {
        var eventList = File.ReadAllText(Path.Combine(GetRepositoryRoot(), "FavGCalSchedulerClone.App", "Views", "Dialogs", "EventListDialog.cs"));
        var bulkDialog = File.ReadAllText(Path.Combine(GetRepositoryRoot(), "FavGCalSchedulerClone.App", "Views", "Dialogs", "BulkEventUpdateDialog.cs"));
        var mainWindow = File.ReadAllText(Path.Combine(GetRepositoryRoot(), "FavGCalSchedulerClone.App", "MainWindow.xaml.cs"));

        Assert.Contains("new Option<string?>(item.Summary, item.Id)", eventList, StringComparison.Ordinal);
        Assert.Contains("nameof(GoogleCalendarSelectionItem.Summary)", bulkDialog, StringComparison.Ordinal);
        Assert.Contains("nameof(GoogleCalendarSelectionItem.Id)", bulkDialog, StringComparison.Ordinal);
        Assert.Contains("_viewModel.AvailableCalendars.ToArray()", mainWindow, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SynchronizeDirtyOnlyAsync_PreviouslySyncedEventWithMissingGoogleId_DoesNotInsertDuplicate()
    {
        var directory = CreateTestDirectory();
        MainViewModel? viewModel = null;
        try
        {
            var repository = await CreateRepositoryAsync(directory);
            var api = new RecordingGoogleCalendarApi();
            var settings = CreateSettings(directory, "work");
            await repository.SaveSettingsAsync(settings);
            var local = new CalendarEvent
            {
                Id = "broken-link",
                CalendarId = "work",
                GoogleEventId = null,
                LastSyncedAt = DateTimeOffset.Now.AddDays(-1),
                Title = "PRIVATE_TITLE_SENTINEL",
                Start = new DateTimeOffset(2026, 8, 20, 9, 0, 0, TimeSpan.FromHours(9)),
                End = new DateTimeOffset(2026, 8, 20, 10, 0, 0, TimeSpan.FromHours(9)),
                IsDirty = true,
                DirtyFields = "Title"
            };
            await repository.SaveEventAsync(local);
            viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository, api));
            await viewModel.InitializeAsync();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.SynchronizeDirtyOnlyAsync());

            Assert.Contains("Google Event ID", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PRIVATE_TITLE_SENTINEL", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(local.Start.ToString("g"), error.Message, StringComparison.Ordinal);
            Assert.Equal(0, api.InsertCount);
            var stored = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(local.Id));
            Assert.True(stored.IsDirty);
            Assert.Null(stored.GoogleEventId);
        }
        finally
        {
            if (viewModel is not null) await viewModel.StopAndDrainForShutdownAsync();
            DeleteTestDirectory(directory);
        }
    }

    [Fact]
    public async Task SynchronizeDirtyOnlyAsync_GenuinelyNewLocalEvent_StillInsertsOnce()
    {
        var directory = CreateTestDirectory();
        MainViewModel? viewModel = null;
        try
        {
            var repository = await CreateRepositoryAsync(directory);
            var api = new RecordingGoogleCalendarApi();
            var settings = CreateSettings(directory, "work");
            await repository.SaveSettingsAsync(settings);
            viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository, api));
            await viewModel.InitializeAsync();
            viewModel.BeginNewEvent(new DateTime(2026, 8, 21));
            viewModel.Title = "New local event";
            viewModel.StartDate = new DateTime(2026, 8, 21);
            viewModel.EndDate = new DateTime(2026, 8, 21);
            viewModel.StartTime = "09:00";
            viewModel.EndTime = "10:00";
            await viewModel.SaveCurrentEventAsync();
            var local = Assert.IsType<CalendarEvent>(viewModel.SelectedEvent);

            var result = await viewModel.SynchronizeDirtyOnlyAsync();

            Assert.True(result.Pushed == 1 && result.Failed == 0,
                $"Synthetic sync did not insert: {result.Message}; pushed={result.Pushed}; failed={result.Failed}");
            Assert.Equal(1, api.InsertCount);
            var stored = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(local.Id));
            Assert.False(stored.IsDirty);
            Assert.False(string.IsNullOrWhiteSpace(stored.GoogleEventId));
        }
        finally
        {
            if (viewModel is not null) await viewModel.StopAndDrainForShutdownAsync();
            DeleteTestDirectory(directory);
        }
    }

    private static string CreateTestDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"google-identity-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task<CalendarRepository> CreateRepositoryAsync(string directory)
    {
        var repository = new CalendarRepository(Path.Combine(directory, "calendar.db"));
        await repository.InitializeAsync();
        return repository;
    }

    private static AppSettings CreateSettings(string directory, params string[] calendarIds)
    {
        var jsonPath = Path.Combine(directory, "synthetic-client.json");
        File.WriteAllText(jsonPath, "{}");
        return new AppSettings
        {
            OAuthClientJsonPath = jsonPath,
            VisibleCalendarIds = calendarIds.ToList(),
            ActiveCalendarId = calendarIds.FirstOrDefault() ?? GoogleCalendarDefaults.PrimaryCalendarId,
            SyncConflictPolicy = SyncConflictPolicy.PreferLocal,
            GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(
                Guid.NewGuid().ToString("N"), "owner@example.test", DateTimeOffset.UtcNow)
        };
    }

    private static void DeleteTestDirectory(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    private static string GetRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FavGCalSchedulerClone.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }

    private sealed class RecordingGoogleCalendarApi : IGoogleCalendarApi, IGoogleCalendarClient
    {
        private int _nextId;
        private readonly object _concurrencyLock = new();
        private int _activeClientCreations;
        private int _maximumConcurrentClientCreations;

        public string? OAuthClientId { get; set; }
        public bool ReadOAuthClientIdFromJson { get; set; }
        public bool DelayClientCreation { get; set; }
        public int MaximumConcurrentClientCreations => Volatile.Read(ref _maximumConcurrentClientCreations);
        public string PrimaryCalendarId { get; set; } = "owner@example.test";
        public int InsertCount { get; private set; }
        public int ClearTokensCallCount { get; private set; }

        public async Task<IGoogleCalendarClient> CreateClientAsync(string clientJsonPath, CancellationToken cancellationToken = default)
        {
            lock (_concurrencyLock)
            {
                _activeClientCreations++;
                _maximumConcurrentClientCreations = Math.Max(_maximumConcurrentClientCreations, _activeClientCreations);
            }

            try
            {
                if (DelayClientCreation)
                {
                    await Task.Delay(20, cancellationToken);
                }

                if (ReadOAuthClientIdFromJson)
                {
                    await using var stream = File.OpenRead(clientJsonPath);
                    using var document = await System.Text.Json.JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                    var root = document.RootElement;
                    if (root.TryGetProperty("installed", out var installed) || root.TryGetProperty("web", out installed))
                    {
                        OAuthClientId = installed.TryGetProperty("client_id", out var clientId) ? clientId.GetString() : null;
                    }
                }

                return this;
            }
            finally
            {
                lock (_concurrencyLock) _activeClientCreations--;
            }
        }

        public void ResetConcurrencyCounters() => Interlocked.Exchange(ref _maximumConcurrentClientCreations, 0);

        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, EventDisplayColors>>(new Dictionary<string, EventDisplayColors>());

        public Task ClearTokensAsync()
        {
            ClearTokensCallCount++;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<GoogleCalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GoogleCalendarInfo>>([new GoogleCalendarInfo("work", "Work", [])]);

        public Task<GoogleCalendarInfo> GetPrimaryCalendarAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new GoogleCalendarInfo(PrimaryCalendarId, "Synthetic primary", IsPrimary: true));

        public Task<Event> InsertEventAsync(string calendarId, Event googleEvent, CancellationToken cancellationToken = default)
        {
            InsertCount++;
            if (string.IsNullOrWhiteSpace(googleEvent.Id)) googleEvent.Id = $"inserted-{++_nextId}";
            else _nextId++;
            googleEvent.ETag = $"etag-{_nextId}";
            return Task.FromResult(googleEvent);
        }

        public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken = default) =>
            Task.FromResult(googleEvent);

        public Task DeleteEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<Event> GetEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default) =>
            throw new KeyNotFoundException(eventId);

        public Task<GoogleEventPage> ListEventsAsync(GoogleEventListRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GoogleEventPage([], null, "next-token"));

        public Task<IReadOnlyList<Event>> ListInstancesAsync(
            string calendarId,
            string recurringEventId,
            DateTimeOffset timeMin,
            DateTimeOffset timeMax,
            bool showDeleted,
            int maxResults,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Event>>([]);
    }
}
