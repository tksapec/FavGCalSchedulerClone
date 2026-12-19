using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;

namespace FavGCalSchedulerClone.Tests;

public sealed class TrayCloseNotificationSettingsTests : IDisposable
{
    private readonly TestTempDirectory _temporaryFiles = new("renewal-tray-close-notification");

    [Fact]
    public async Task FirstCloseNoticeSetting_PersistsAndPreventsRepeatNotice()
    {
        var databasePath = Path.Combine(_temporaryFiles.RootPath, "calendar.db");
        var repository = new CalendarRepository(databasePath);
        await repository.InitializeAsync();
        var viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository));
        MainViewModel? reloadedViewModel = null;
        try
        {
            await viewModel.InitializeAsync();

            Assert.False(viewModel.HasShownTrayCloseNotification);
            await viewModel.MarkTrayCloseNotificationShownAsync();

            Assert.True(viewModel.HasShownTrayCloseNotification);
            var persisted = await repository.LoadSettingsAsync();
            Assert.True(persisted.HasShownTrayCloseNotification);

            var reloadedRepository = new CalendarRepository(databasePath);
            reloadedViewModel = new MainViewModel(reloadedRepository, new GoogleCalendarSyncService(reloadedRepository));
            await reloadedViewModel.InitializeAsync();
            Assert.True(reloadedViewModel.HasShownTrayCloseNotification);
        }
        finally
        {
            if (reloadedViewModel is not null) await reloadedViewModel.StopAndDrainForShutdownAsync();
            await viewModel.StopAndDrainForShutdownAsync();
        }
    }

    public void Dispose() => _temporaryFiles.Dispose();
}
