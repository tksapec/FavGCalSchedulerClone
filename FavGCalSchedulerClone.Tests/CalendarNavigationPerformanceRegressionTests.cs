using System.Collections.Specialized;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Tests;

public sealed class CalendarNavigationPerformanceRegressionTests
{
    [Fact]
    public async Task CachedMonthNavigation_DefersSnapshotApplicationUntilDebounceCompletes()
    {
        await using var scope = await CreateViewModelAsync();
        var viewModel = scope.ViewModel;
        var cachedTarget = viewModel.CurrentMonth.AddMonths(-1);
        await viewModel.NavigateToDateAsync(cachedTarget);
        await viewModel.NavigateToDateAsync(cachedTarget.AddMonths(1));
        Assert.True(viewModel.IsCalendarMonthCached(cachedTarget));

        viewModel.NavigationRefreshDelay = TimeSpan.FromHours(1);
        var appliedSnapshots = 0;
        viewModel.BeforeApplyCalendarSnapshot = _ => appliedSnapshots++;

        viewModel.PreviousMonthCommand.Execute(null);

        Assert.Equal(cachedTarget, viewModel.CurrentMonth);
        Assert.Equal(0, appliedSnapshots);
        Assert.All(viewModel.CalendarDays, day => Assert.Empty(day.Events));
    }

    [Fact]
    public async Task MonthNavigation_DefaultDebounceLeavesTimeForRapidInput()
    {
        await using var scope = await CreateViewModelAsync();
        var viewModel = scope.ViewModel;
        var cachedTarget = viewModel.CurrentMonth.AddMonths(-1);
        await viewModel.NavigateToDateAsync(cachedTarget);
        await viewModel.NavigateToDateAsync(cachedTarget.AddMonths(1));

        var appliedSnapshots = 0;
        viewModel.BeforeApplyCalendarSnapshot = _ => Interlocked.Increment(ref appliedSnapshots);
        viewModel.PreviousMonthCommand.Execute(null);
        await Task.Delay(50);

        Assert.Equal(0, Volatile.Read(ref appliedSnapshots));
        await WaitUntilAsync(() => Volatile.Read(ref appliedSnapshots) == 1);
    }

    [Fact]
    public async Task WeekNavigation_KeepsExistingShortRefreshDelay()
    {
        await using var scope = await CreateViewModelAsync();
        var viewModel = scope.ViewModel;
        viewModel.CurrentViewMode = CalendarViewMode.Week;
        await viewModel.NavigateToDateAsync(DateTime.Today);

        var appliedSnapshots = 0;
        viewModel.BeforeApplyCalendarSnapshot = _ => Interlocked.Increment(ref appliedSnapshots);
        viewModel.NextMonthCommand.Execute(null);
        await Task.Delay(50);

        Assert.Equal(1, Volatile.Read(ref appliedSnapshots));
    }

    [Fact]
    public async Task DistantMonthNavigation_ReplacesCalendarInBulkWithoutResettingOldChildCollections()
    {
        await using var scope = await CreateViewModelAsync();
        var viewModel = scope.ViewModel;
        viewModel.NavigationRefreshDelay = TimeSpan.FromHours(1);
        var oldDays = viewModel.CalendarDays.ToArray();
        var calendarResets = 0;
        var visibleResets = 0;
        var oldEventResets = 0;
        var oldSegmentResets = 0;
        viewModel.CalendarDays.CollectionChanged += (_, e) => calendarResets += IsReset(e);
        viewModel.VisibleCalendarDays.CollectionChanged += (_, e) => visibleResets += IsReset(e);
        foreach (var day in oldDays)
        {
            day.Events.CollectionChanged += (_, e) => oldEventResets += IsReset(e);
            day.Segments.CollectionChanged += (_, e) => oldSegmentResets += IsReset(e);
        }

        viewModel.CurrentMonth = viewModel.CurrentMonth.AddYears(5);

        Assert.Equal(1, calendarResets);
        Assert.Equal(1, visibleResets);
        Assert.Equal(0, oldEventResets);
        Assert.Equal(0, oldSegmentResets);
        Assert.DoesNotContain(viewModel.CalendarDays, day => oldDays.Contains(day));
    }

    [Fact]
    public async Task YearNavigation_ReusesOverlappingSnapshotsWhenWideWindowRecenters()
    {
        await using var scope = await CreateViewModelAsync();
        var viewModel = scope.ViewModel;
        await WaitUntilAsync(() =>
            viewModel.CalendarCacheCount == MainViewModel.CalendarSnapshotCacheCapacity
            && viewModel.GetCalendarPrefetchRequirement(viewModel.CurrentMonth) == CalendarPrefetchRequirement.None);
        var prefetchedAfterYearMove = 0;
        viewModel.BeforePrefetchCalendarMonth = _ => Interlocked.Increment(ref prefetchedAfterYearMove);

        viewModel.NextYearCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.GetCalendarPrefetchRequirement(viewModel.CurrentMonth) == CalendarPrefetchRequirement.None);

        Assert.Equal(12, prefetchedAfterYearMove);
        Assert.Equal(MainViewModel.CalendarSnapshotCacheCapacity, viewModel.CalendarCacheCount);
    }

    [Fact]
    public async Task RapidYearNavigation_CancelsIdlePrefetchBeforeWideDatabaseLoad()
    {
        await using var scope = await CreateViewModelAsync();
        var viewModel = scope.ViewModel;
        await WaitUntilAsync(() => viewModel.GetCalendarPrefetchRequirement(viewModel.CurrentMonth) == CalendarPrefetchRequirement.None);
        viewModel.NavigationRefreshDelay = TimeSpan.Zero;
        viewModel.CalendarPrefetchDelay = TimeSpan.FromMilliseconds(200);
        var wideLoads = 0;
        viewModel.BeforeLoadCalendarPrefetchDataAsync = (_, _) =>
        {
            Interlocked.Increment(ref wideLoads);
            return Task.CompletedTask;
        };

        viewModel.NextYearCommand.Execute(null);
        await Task.Delay(50);
        viewModel.NextYearCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.GetCalendarPrefetchRequirement(viewModel.CurrentMonth) == CalendarPrefetchRequirement.None);

        Assert.Equal(1, wideLoads);
    }

    private static int IsReset(NotifyCollectionChangedEventArgs args) =>
        args.Action == NotifyCollectionChangedAction.Reset ? 1 : 0;

    private static async Task<TestViewModelScope> CreateViewModelAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"calendar-navigation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var repository = new CalendarRepository(Path.Combine(directory, "calendar.db"));
        await repository.InitializeAsync();
        var viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository));
        await viewModel.InitializeAsync();
        return new TestViewModelScope(directory, viewModel);
    }

    private sealed class TestViewModelScope(string directory, MainViewModel viewModel) : IAsyncDisposable
    {
        public MainViewModel ViewModel { get; } = viewModel;

        public async ValueTask DisposeAsync()
        {
            ViewModel.CancelPendingSearch();
            await ViewModel.FlushDisplayMonthPersistenceAsync();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var timeout = DateTime.UtcNow.AddSeconds(8);
        while (!predicate())
        {
            if (DateTime.UtcNow >= timeout)
            {
                throw new TimeoutException("Condition was not met within the test timeout.");
            }

            await Task.Delay(20);
        }
    }
}
