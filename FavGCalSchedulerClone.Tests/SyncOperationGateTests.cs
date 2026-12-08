using System.Reflection;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;
using Google.Apis.Calendar.v3.Data;

namespace FavGCalSchedulerClone.Tests;

public sealed class SyncOperationGateTests : IAsyncLifetime
{
    private readonly TestTempDirectory _temporaryFiles = new("renewal-sync-operation-gate");
    private readonly List<MainViewModel> _viewModels = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var viewModel in _viewModels)
            await viewModel.StopAndDrainForShutdownAsync();
        _temporaryFiles.Dispose();
    }

    private MainViewModel Track(MainViewModel viewModel)
    {
        _viewModels.Add(viewModel);
        return viewModel;
    }

    [Fact]
    public async Task ClearSyncDiagnosticsAsync_WaitsForExistingSyncDataOperation()
    {
        var viewModel = await CreateViewModelAsync();
        var gate = GetSyncDataOperationGate(viewModel);
        await gate.WaitAsync();
        Task clearTask;
        try
        {
            clearTask = viewModel.ClearSyncDiagnosticsAsync();
            Assert.False(clearTask.IsCompleted);
        }
        finally
        {
            gate.Release();
        }

        await clearTask;
    }

    [Fact]
    public async Task SynchronizeDirtyOnlyAsync_WaitsBeforeSelectingDirtyTargets()
    {
        var googleApi = new BoundGoogleCalendarApi();
        var (viewModel, repository) = await CreateBoundViewModelAsync(googleApi);
        var gate = GetSyncDataOperationGate(viewModel);
        await gate.WaitAsync();
        Task<SyncResult> syncTask;
        try
        {
            syncTask = viewModel.SynchronizeDirtyOnlyAsync();
            Assert.False(syncTask.IsCompleted);
            await repository.SaveEventAsync(CreateDirtyEvent("added-while-sync-waits"));
        }
        finally
        {
            gate.Release();
        }

        var result = await syncTask;
        Assert.Equal(1, result.Failed);
        Assert.True(googleApi.ListCalendarsCallCount > 0);
    }

    [Fact]
    public async Task ResyncFailedItemsAsync_WaitsBeforeFilteringCurrentDirtyTargets()
    {
        var googleApi = new BoundGoogleCalendarApi();
        var (viewModel, repository) = await CreateBoundViewModelAsync(googleApi);
        var gate = GetSyncDataOperationGate(viewModel);
        await gate.WaitAsync();
        Task<SyncResult> retryTask;
        try
        {
            retryTask = viewModel.ResyncFailedItemsAsync(["added-while-retry-waits"]);
            Assert.False(retryTask.IsCompleted);
            await repository.SaveEventAsync(CreateDirtyEvent("added-while-retry-waits"));
        }
        finally
        {
            gate.Release();
        }

        var result = await retryTask;
        Assert.Equal(1, result.Failed);
        Assert.True(googleApi.ListCalendarsCallCount > 0);
    }

    [Fact]
    public async Task LoadSyncDiagnosticsAsync_WaitsForStableSyncDataSnapshot()
    {
        var viewModel = await CreateViewModelAsync();
        var gate = GetSyncDataOperationGate(viewModel);
        await gate.WaitAsync();
        Task diagnosticsTask;
        try
        {
            diagnosticsTask = viewModel.LoadSyncDiagnosticsAsync();
            Assert.False(diagnosticsTask.IsCompleted);
        }
        finally
        {
            gate.Release();
        }

        await diagnosticsTask;
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Fact]
    public async Task ReloadAvailableCalendarsAsync_WaitsForExistingGoogleOperation()
    {
        var viewModel = await CreateViewModelAsync();
        var gate = GetSyncDataOperationGate(viewModel);
        await gate.WaitAsync();
        Task reloadTask;
        try
        {
            reloadTask = viewModel.ReloadAvailableCalendarsAsync();
            Assert.False(reloadTask.IsCompleted);
        }
        finally
        {
            gate.Release();
        }

        await reloadTask;
    }

    [Fact]
    public async Task ClearTokensAsync_WaitsForExistingGoogleOperationWithoutTouchingRealTokenStore()
    {
        var googleApi = new RecordingGoogleCalendarApi();
        var viewModel = await CreateViewModelAsync(googleApi);
        var gate = GetSyncDataOperationGate(viewModel);
        await gate.WaitAsync();
        Task clearTokensTask;
        try
        {
            clearTokensTask = viewModel.ClearTokensAsync();
            Assert.False(clearTokensTask.IsCompleted);
            Assert.Equal(0, googleApi.ClearTokensCallCount);
        }
        finally
        {
            gate.Release();
        }

        await clearTokensTask;
        Assert.Equal(1, googleApi.ClearTokensCallCount);
    }

    [Fact]
    public async Task AuthorizeGoogleAsync_WaitsForExistingGoogleOperation()
    {
        var viewModel = await CreateViewModelAsync();
        var gate = GetSyncDataOperationGate(viewModel);
        await gate.WaitAsync();
        Task authorizeTask;
        try
        {
            authorizeTask = viewModel.AuthorizeGoogleAsync();
            Assert.False(authorizeTask.IsCompleted);
        }
        finally
        {
            gate.Release();
        }

        await authorizeTask;
    }

    [Fact]
    public async Task RestoreAllCalendarsAsync_WaitsForExistingSyncDataOperationBeforeReadingBackup()
    {
        var viewModel = await CreateViewModelAsync();
        var gate = GetSyncDataOperationGate(viewModel);
        await gate.WaitAsync();
        Task<RestoreResult> restoreTask;
        try
        {
            restoreTask = viewModel.RestoreAllCalendarsAsync(
                Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.zip"));
            Assert.False(restoreTask.IsCompleted);
        }
        finally
        {
            gate.Release();
        }

        await Assert.ThrowsAnyAsync<Exception>(async () => await restoreTask);
        Assert.Equal(0, GetDatabaseMaintenanceState(viewModel));
    }

    [Fact]
    public async Task RestoreAllCalendarsAsync_ReinitializesWithoutReenteringTheOwnedSyncGate()
    {
        var directory = Path.Combine(_temporaryFiles.RootPath, "restore");
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.db");
        var targetPath = Path.Combine(directory, "target.db");
        var backupPath = Path.Combine(directory, "backup.zip");
        var backupService = new BackupService();

        var sourceRepository = new CalendarRepository(sourcePath);
        await sourceRepository.InitializeAsync();
        await sourceRepository.SaveSettingsAsync(new AppSettings { StartupTabIndex = 3 });
        await backupService.CreateBackupAsync(sourcePath, backupPath);

        var targetRepository = new CalendarRepository(targetPath);
        await targetRepository.InitializeAsync();
        var viewModel = Track(new MainViewModel(targetRepository, new GoogleCalendarSyncService(targetRepository, new RecordingGoogleCalendarApi())));
        await viewModel.InitializeAsync();

        await viewModel.RestoreAllCalendarsAsync(backupPath).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(3, viewModel.StartupTabIndex);
        Assert.Equal(1, GetSyncDataOperationGate(viewModel).CurrentCount);
        Assert.Equal(0, GetDatabaseMaintenanceState(viewModel));
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Fact]
    public async Task SyncDataOperation_IsRejectedWhileRestoreMaintenanceIsActive()
    {
        var viewModel = await CreateViewModelAsync();
        var maintenanceField = typeof(MainViewModel).GetField(
            "_databaseMaintenanceInProgress",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(maintenanceField);
        maintenanceField!.SetValue(viewModel, 1);
        try
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                viewModel.ClearSyncDiagnosticsAsync());
            Assert.Contains("リストア", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            maintenanceField.SetValue(viewModel, 0);
        }
    }

    private async Task<MainViewModel> CreateViewModelAsync(IGoogleCalendarApi? googleApi = null)
    {
        var dbPath = Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        var syncService = googleApi is null
            ? new GoogleCalendarSyncService(repository)
            : new GoogleCalendarSyncService(repository, googleApi);
        var viewModel = Track(new MainViewModel(repository, syncService));
        await viewModel.InitializeAsync();
        return viewModel;
    }

    private async Task<(MainViewModel ViewModel, CalendarRepository Repository)> CreateBoundViewModelAsync(
        BoundGoogleCalendarApi googleApi)
    {
        var dbPath = Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        var clientJsonPath = Path.Combine(_temporaryFiles.RootPath, "synthetic-client.json");
        await File.WriteAllTextAsync(clientJsonPath, "{}");
        await repository.SaveSettingsAsync(new AppSettings
        {
            OAuthClientJsonPath = clientJsonPath,
            GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(
                Guid.NewGuid().ToString("N"), "owner@example.test", DateTimeOffset.UtcNow, RequiresConfirmation: false)
            {
                OAuthClientId = "synthetic-client-id"
            },
            ActiveCalendarId = "primary",
            VisibleCalendarIds = ["primary"]
        });

        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository, googleApi)));
        await viewModel.InitializeAsync();
        return (viewModel, repository);
    }

    private static CalendarEvent CreateDirtyEvent(string id)
    {
        var now = DateTimeOffset.UtcNow;
        return new CalendarEvent
        {
            Id = id,
            CalendarId = "primary",
            Title = "Synthetic dirty event",
            Start = now.AddDays(1),
            End = now.AddDays(1).AddHours(1),
            UpdatedAt = now,
            IsDirty = true,
            DirtyFields = "Title"
        };
    }



    private static SemaphoreSlim GetSyncDataOperationGate(MainViewModel viewModel)
    {
        var field = typeof(MainViewModel).GetField(
            "_syncDataOperationGate",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<SemaphoreSlim>(field!.GetValue(viewModel));
    }

    private static int GetDatabaseMaintenanceState(MainViewModel viewModel)
    {
        var field = typeof(MainViewModel).GetField(
            "_databaseMaintenanceInProgress",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<int>(field!.GetValue(viewModel));
    }

    private sealed class RecordingGoogleCalendarApi : IGoogleCalendarApi
    {
        public int ClearTokensCallCount { get; private set; }

        public Task<IGoogleCalendarClient> CreateClientAsync(string clientJsonPath, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("A Google client should not be created in this gate test.");

        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<string, EventDisplayColors>>(
                new Dictionary<string, EventDisplayColors>(StringComparer.Ordinal));

        public Task ClearTokensAsync()
        {
            ClearTokensCallCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class BoundGoogleCalendarApi : IGoogleCalendarApi
    {
        private readonly BoundGoogleCalendarClient _client;

        public BoundGoogleCalendarApi() => _client = new BoundGoogleCalendarClient(this);

        public int ListCalendarsCallCount { get; private set; }

        public Task<IGoogleCalendarClient> CreateClientAsync(string clientJsonPath, CancellationToken cancellationToken = default)
            => Task.FromResult<IGoogleCalendarClient>(_client);

        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<string, EventDisplayColors>>(
                new Dictionary<string, EventDisplayColors>(StringComparer.Ordinal));

        public Task ClearTokensAsync() => Task.CompletedTask;

        private sealed class BoundGoogleCalendarClient(BoundGoogleCalendarApi owner) : IGoogleCalendarClient
        {
            public string? OAuthClientId => "synthetic-client-id";

            public Task<GoogleCalendarInfo> GetPrimaryCalendarAsync(CancellationToken cancellationToken = default)
                => Task.FromResult(new GoogleCalendarInfo("owner@example.test", "Synthetic primary", IsPrimary: true));

            public Task<IReadOnlyList<GoogleCalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken = default)
            {
                owner.ListCalendarsCallCount++;
                IReadOnlyList<GoogleCalendarInfo> calendars = [
                    new GoogleCalendarInfo("owner@example.test", "Synthetic primary", IsPrimary: true)
                ];
                return Task.FromResult(calendars);
            }

            public Task<Event> InsertEventAsync(string calendarId, Event googleEvent, CancellationToken cancellationToken = default)
                => Task.FromResult(new Event { Id = googleEvent.Id, ETag = "synthetic-etag" });

            public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken = default)
                => Task.FromResult(new Event { Id = eventId, ETag = "synthetic-etag" });

            public Task DeleteEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
                => Task.CompletedTask;

            public Task<Event> GetEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
                => Task.FromResult(new Event { Id = eventId, ETag = "synthetic-etag" });

            public Task<GoogleEventPage> ListEventsAsync(GoogleEventListRequest request, CancellationToken cancellationToken = default)
                => Task.FromResult(new GoogleEventPage([], null, "synthetic-sync-token"));

            public Task<IReadOnlyList<Event>> ListInstancesAsync(
                string calendarId,
                string recurringEventId,
                DateTimeOffset timeMin,
                DateTimeOffset timeMax,
                bool showDeleted,
                int maxResults,
                CancellationToken cancellationToken = default)
                => Task.FromResult<IReadOnlyList<Event>>([]);
        }
    }
}
