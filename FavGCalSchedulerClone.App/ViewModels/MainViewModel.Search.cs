using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.App.ViewModels;

public sealed partial class MainViewModel
{
    private CalendarViewMode? _searchReturnViewMode;
    private int _searchGeneration;
    private CancellationTokenSource? _quickSearchCancellation;
    private readonly AsyncOperationTracker _quickSearchOperations = new();
    private bool _isQuickSearchRunning;

    public bool IsQuickSearchRunning
    {
        get => _isQuickSearchRunning;
        private set => SetProperty(ref _isQuickSearchRunning, value);
    }

    public Task RunCurrentYearSearchAsync()
    {
        if (Volatile.Read(ref _shutdownRequested) != 0) return Task.CompletedTask;
        return _quickSearchOperations.TryStart(RunCurrentYearSearchCoreAsync) ?? Task.CompletedTask;
    }

    private async Task RunCurrentYearSearchCoreAsync(CancellationToken shutdownToken)
    {
        var searchWasVisible = IsSearchResultsVisible;
        var previousView = CurrentViewMode;
        var year = CurrentMonth.Year;
        var query = SearchQuery;
        var generation = Interlocked.Increment(ref _searchGeneration);
        var cancellation = BeginQuickSearch(shutdownToken);

        try
        {
            if (!await RunSearchForYearAsync(year, query, generation, previousView, cancellation.Token, requireCurrentYearMatch: true))
            {
                return;
            }

            if (!searchWasVisible || previousView != CalendarViewMode.Month)
            {
                _searchReturnViewMode = previousView;
            }

            if (CurrentViewMode != CalendarViewMode.Month)
            {
                CurrentViewMode = CalendarViewMode.Month;
            }
        }
        finally
        {
            FinishQuickSearch(cancellation);
        }
    }

    private async Task<bool> RunSearchForYearAsync(
        int year,
        string query,
        int generation,
        CalendarViewMode expectedView,
        CancellationToken cancellationToken,
        bool requireCurrentYearMatch = false)
    {
        IReadOnlyList<CalendarEvent> results;
        try
        {
            results = await SearchYearEventsAsync(new DateTime(year, 1, 1), query, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch when (generation != Volatile.Read(ref _searchGeneration))
        {
            return false;
        }
        if (generation != Volatile.Read(ref _searchGeneration)
            || !string.Equals(SearchQuery, query, StringComparison.Ordinal)
            || CurrentViewMode != expectedView
            || (requireCurrentYearMatch && CurrentMonth.Year != year))
        {
            return false;
        }

        _searchResultsYear = year;
        var selectedSearchResult = SelectedSearchResult;
        _searchResults.ReplaceAll(results);
        SelectedSearchResult = null;
        if (selectedSearchResult is not null && ReferenceEquals(SelectedEvent, selectedSearchResult))
        {
            SelectedEvent = null;
        }

        IsSearchResultsVisible = true;
        OnPropertyChanged(nameof(SearchResultsScopeText));
        Status = string.IsNullOrWhiteSpace(query)
            ? $"{year}年の予定を表示しています: {results.Count}件"
            : $"「{query.Trim()}」の検索結果: {results.Count}件";
        return true;
    }

    public Task RefreshCurrentYearSearchAsync()
    {
        if (Volatile.Read(ref _shutdownRequested) != 0) return Task.CompletedTask;
        return _quickSearchOperations.TryStart(RefreshCurrentYearSearchCoreAsync) ?? Task.CompletedTask;
    }

    private async Task RefreshCurrentYearSearchCoreAsync(CancellationToken shutdownToken)
    {
        if (!IsSearchResultsVisible)
        {
            return;
        }

        var year = _searchResultsYear ?? CurrentMonth.Year;
        var query = SearchQuery;
        var expectedView = CurrentViewMode;
        var generation = Interlocked.Increment(ref _searchGeneration);
        var cancellation = BeginQuickSearch(shutdownToken);
        try
        {
            await RunSearchForYearAsync(year, query, generation, expectedView, cancellation.Token);
        }
        finally
        {
            FinishQuickSearch(cancellation);
        }
    }

    private void ClearCurrentYearSearch()
    {
        CancelPendingSearch();
        var returnViewMode = _searchReturnViewMode;
        var selectedSearchResult = SelectedSearchResult;
        _searchReturnViewMode = null;
        SearchQuery = "";
        _searchResults.Clear();
        _searchResultsYear = null;
        SelectedSearchResult = null;
        if (selectedSearchResult is not null && ReferenceEquals(SelectedEvent, selectedSearchResult))
        {
            SelectedEvent = null;
        }

        IsSearchResultsVisible = false;
        OnPropertyChanged(nameof(SearchResultsScopeText));

        if (returnViewMode is { } viewMode && CurrentViewMode == CalendarViewMode.Month)
        {
            CurrentViewMode = viewMode;
        }

        Status = "検索結果を閉じました。";
    }

    public void CancelPendingSearch()
    {
        Interlocked.Increment(ref _searchGeneration);
        CancelSearch(Interlocked.Exchange(ref _quickSearchCancellation, null));
        IsQuickSearchRunning = false;
    }

    private CancellationTokenSource BeginQuickSearch(CancellationToken shutdownToken = default)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        CancelSearch(Interlocked.Exchange(ref _quickSearchCancellation, cancellation));
        IsQuickSearchRunning = true;
        return cancellation;
    }

    private void FinishQuickSearch(CancellationTokenSource cancellation)
    {
        var active = Interlocked.CompareExchange(ref _quickSearchCancellation, null, cancellation);
        if (ReferenceEquals(active, cancellation)) IsQuickSearchRunning = false;
        cancellation.Dispose();
    }

    private static void CancelSearch(CancellationTokenSource? cancellation)
    {
        try { cancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
