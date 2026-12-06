namespace FavGCalSchedulerClone.Tests;

public sealed class EventListSearchConcurrencyRegressionTests
{
    [Fact]
    public void EventListRefresh_PreservesSelectionForRowsThatRemainInResults()
    {
        var first = new FavGCalSchedulerClone.App.Models.CalendarEvent { Id = "first", Title = "Updated first" };
        var removed = new FavGCalSchedulerClone.App.Models.CalendarEvent { Id = "removed" };
        var refreshed = new FavGCalSchedulerClone.App.Models.CalendarEvent { Id = "first", Title = "Refreshed first" };

        var selected = FavGCalSchedulerClone.App.Views.Dialogs.EventListSelectionRestore.GetRetainedSelection(
            [first.Id, removed.Id],
            [refreshed]);

        var retained = Assert.Single(selected);
        Assert.Same(refreshed, retained);
        Assert.Equal("Refreshed first", retained.Title);
    }

    [Fact]
    public async Task EventListRefresh_RestoresRetainedSelectionsAfterReplacingRows()
    {
        var source = await File.ReadAllTextAsync(SourcePath());
        var replaceStart = source.IndexOf("private static void ReplaceEventItems(", StringComparison.Ordinal);
        var updateStatus = source.IndexOf("private static void UpdateStatus(", replaceStart, StringComparison.Ordinal);
        Assert.True(replaceStart >= 0 && updateStatus > replaceStart);
        var replaceMethod = source[replaceStart..updateStatus];

        Assert.Contains("var selectedIds = GetSelectedIds(grid);", replaceMethod, StringComparison.Ordinal);
        Assert.Contains("GetRetainedSelection(selectedIds, eventItems)", replaceMethod, StringComparison.Ordinal);
        Assert.Contains("grid.SelectedItems.Add(selectedEvent)", replaceMethod, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EventListSearch_OnlyLatestSuccessfulRequestMayCommitResultsAndFilter()
    {
        var source = await File.ReadAllTextAsync(SourcePath());

        Assert.Contains("LatestSearchRequestCoordinator searchCoordinator", source, StringComparison.Ordinal);
        Assert.Contains("searchCoordinator.Begin()", source, StringComparison.Ordinal);
        Assert.Contains("!operation.IsCurrent", source, StringComparison.Ordinal);
        Assert.Contains("request.SearchPageAsync(nextFilter, 0, null, operation.Token)", source, StringComparison.Ordinal);

        var reloadIndex = source.IndexOf("var refreshed = await request.SearchPageAsync(nextFilter, 0, null, operation.Token);", StringComparison.Ordinal);
        var commitIndex = source.IndexOf("updateCurrentFilter(nextFilter);", StringComparison.Ordinal);
        Assert.True(reloadIndex >= 0, "The search must load results before committing the filter.");
        Assert.True(commitIndex > reloadIndex, "The filter must be committed only after the latest search loads successfully.");
    }

    [Fact]
    public async Task EventListSearch_IgnoresFailuresFromSupersededRequests()
    {
        var source = await File.ReadAllTextAsync(SourcePath());

        Assert.Contains("catch when (!operation.IsCurrent || !window.IsVisible)", source, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EventListMutations_InvalidatePendingSearchBeforeChangingTheList()
    {
        var source = await File.ReadAllTextAsync(SourcePath());

        Assert.Contains("Action invalidatePendingSearch", source, StringComparison.Ordinal);
        Assert.True(CountOccurrences(source, "invalidatePendingSearch();") >= 2,
            "Both row editing and bulk mutations must invalidate an older in-flight search before they can reload the list.");
    }

    [Fact]
    public async Task EventListClose_InvalidatesPendingSearchBeforeWindowIsDisposed()
    {
        var source = await File.ReadAllTextAsync(SourcePath());
        var closeInvalidation = source.IndexOf("window.Closing += (_, _) => invalidatePendingSearch();", StringComparison.Ordinal);
        var disposal = source.IndexOf("window.Closed += (_, _) => searchCoordinator.Dispose();", StringComparison.Ordinal);

        Assert.True(closeInvalidation >= 0 && disposal >= 0,
            "Closing must invalidate a pending search and the closed handler must dispose its request coordinator.");
    }

    [Fact]
    public async Task BulkMutations_RevalidateTheSelectedRowsAgainstTheCurrentSearchSnapshot()
    {
        var source = await File.ReadAllTextAsync(SourcePath());

        Assert.Equal(2, CountOccurrences(source, "ConfirmSelectionStillCurrentAsync(request, ids,"));
        Assert.Contains("latest.WasInvalidated", source, StringComparison.Ordinal);
        Assert.Contains("selected.Length == selectedIds.Count", source, StringComparison.Ordinal);
        Assert.Contains("一括処理を中止しました", source, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BulkEditAndDelete_InvalidatePendingSearchBeforeOpeningConfirmationUi()
    {
        var source = await File.ReadAllTextAsync(SourcePath());
        var bulkEditStart = source.IndexOf("bulkEdit.Click +=", StringComparison.Ordinal);
        var bulkDeleteStart = source.IndexOf("bulkDelete.Click +=", StringComparison.Ordinal);
        Assert.True(bulkEditStart >= 0 && bulkDeleteStart > bulkEditStart);

        var bulkEditHandler = source[bulkEditStart..bulkDeleteStart];
        var editInvalidate = bulkEditHandler.IndexOf("invalidatePendingSearch();", StringComparison.Ordinal);
        var editDialog = bulkEditHandler.IndexOf("BulkEventUpdateDialog.Show", StringComparison.Ordinal);
        Assert.True(editInvalidate >= 0 && editDialog > editInvalidate,
            "An in-flight search must be invalidated before the bulk-edit modal opens, otherwise it can replace the visible selection while the modal is open.");

        var bulkDeleteHandler = source[bulkDeleteStart..];
        var deleteInvalidate = bulkDeleteHandler.IndexOf("invalidatePendingSearch();", StringComparison.Ordinal);
        var deletePrompt = bulkDeleteHandler.IndexOf("MessageBox.Show", StringComparison.Ordinal);
        Assert.True(deleteInvalidate >= 0 && deletePrompt > deleteInvalidate,
            "An in-flight search must be invalidated before the bulk-delete confirmation opens, otherwise the captured IDs can diverge from the visible selection.");
    }

    [Fact]
    public async Task CustomSearchRange_NormalizesReversedDatesBeforeBuildingFilter()
    {
        var source = await File.ReadAllTextAsync(SourcePath());
        var createFilterStart = source.IndexOf("private static EventListFilter CreateFilter", StringComparison.Ordinal);
        var addColumnsStart = source.IndexOf("private static void AddColumns", createFilterStart, StringComparison.Ordinal);
        Assert.True(createFilterStart >= 0 && addColumnsStart > createFilterStart);
        var createFilter = source[createFilterStart..addColumnsStart];

        Assert.Contains("if (selectedEnd < selectedStart)", createFilter, StringComparison.Ordinal);
        Assert.Contains("(selectedStart, selectedEnd) = (selectedEnd, selectedStart);", createFilter, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string source, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = source.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static string SourcePath() => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory,
        "..", "..", "..", "..",
        "FavGCalSchedulerClone.App",
        "Views",
        "Dialogs",
        "EventListDialog.cs"));
}
