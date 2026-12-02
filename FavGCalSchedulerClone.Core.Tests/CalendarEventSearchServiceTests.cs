using System.Globalization;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class CalendarEventSearchServiceTests
{
    [Fact]
    public async Task AllRange_IncludesStoredEventsBeyondLegacy1900To2100Window_AndReportsRecurrenceHorizon()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        await fixture.SaveAsync("before", new DateTimeOffset(1700, 1, 2, 9, 0, 0, TimeSpan.Zero), "日本語 Alpha");
        await fixture.SaveAsync("after", new DateTimeOffset(2500, 1, 2, 9, 0, 0, TimeSpan.Zero), "Beta 😀");
        await fixture.SaveAsync("future-master", new DateTimeOffset(2500, 2, 1, 9, 0, 0, TimeSpan.Zero), "Future series",
            recurrenceJson: "[\"RRULE:FREQ=DAILY;COUNT=2\"]", googleEventId: "future-master-google");
        await fixture.SaveAsync("future-exception", new DateTimeOffset(2500, 2, 2, 12, 0, 0, TimeSpan.Zero), "Moved future occurrence",
            recurringEventId: "future-master-google", originalStart: new DateTimeOffset(2500, 2, 2, 9, 0, 0, TimeSpan.Zero), isRecurrenceException: true);

        var result = await fixture.SearchAsync(new EventListFilter(
            "", EventKindFilter.All, EventSearchRange.All, new DateTime(2026, 1, 1)));

        Assert.Equal(["before", "after"], result.Events.Select(item => item.Id));
        Assert.True(result.HasBoundedRecurrenceExpansion);
    }

    [Fact]
    public async Task Search_PreservesSubstringCultureAndExplicitHiddenCalendarSemantics()
    {
        await using var fixture = await SearchFixture.CreateAsync(visibleCalendarIds: new HashSet<string>(["visible"], StringComparer.Ordinal));
        await fixture.SaveAsync("visible-event", new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero), "Meeting Alpha", calendarId: "visible");
        await fixture.SaveAsync("hidden-event", new DateTimeOffset(2026, 5, 2, 9, 0, 0, TimeSpan.Zero), "Hidden Meeting", calendarId: "hidden");

        var visible = await fixture.SearchAsync(new EventListFilter(
            "meet", EventKindFilter.Schedule, EventSearchRange.Year, new DateTime(2026, 1, 1)));
        var explicitHidden = await fixture.SearchAsync(new EventListFilter(
            "MEETING", EventKindFilter.All, EventSearchRange.Year, new DateTime(2026, 1, 1), CalendarId: "hidden"));

        Assert.Equal(["visible-event"], visible.Events.Select(item => item.Id));
        Assert.Equal(["hidden-event"], explicitHidden.Events.Select(item => item.Id));
    }

    [Fact]
    public async Task Search_PreservesConcatenatedFieldSubstringAndInclusiveCustomEndDate()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        await fixture.SaveAsync("end-day", new DateTimeOffset(2026, 4, 2, 23, 30, 0, TimeSpan.FromHours(9)), "Alpha", description: "Beta");
        await fixture.SaveAsync("next-day", new DateTimeOffset(2026, 4, 3, 0, 30, 0, TimeSpan.FromHours(9)), "Alpha", description: "Beta");
        var loaded = await fixture.LoadCandidatesAsync(
            new DateTimeOffset(2026, 4, 2, 0, 0, 0, TimeSpan.FromHours(9)),
            new DateTimeOffset(2026, 4, 3, 0, 0, 0, TimeSpan.FromHours(9)), null!);
        Assert.Equal("Alpha Beta", loaded.Single(item => item.Id == "end-day").SearchText);

        var result = await fixture.SearchAsync(new EventListFilter(
            "pha Beta", EventKindFilter.All, EventSearchRange.Custom, new DateTime(2026, 4, 2),
            StartDate: new DateTime(2026, 4, 2), EndDate: new DateTime(2026, 4, 2)));

        Assert.Equal(["end-day"], result.Events.Select(item => item.Id));
    }

    [Fact]
    public async Task Search_FiltersRecurringMastersBeforeOccurrenceMaterializationButKeepsMatchingExceptions()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        var start = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
        await fixture.SaveAsync("matching-series", start, "日本語 alpha",
            recurrenceJson: "[\"RRULE:FREQ=DAILY;COUNT=3\",\"EXDATE:20260502T090000Z\"]");
        await fixture.SaveAsync("other-series", start, "別の会議",
            recurrenceJson: "[\"RRULE:FREQ=DAILY;COUNT=3\"]", googleEventId: "other-remote");
        await fixture.SaveAsync("matching-moved-exception", start.AddDays(2), "独立した検索語",
            recurringEventId: "other-remote", originalStart: start, isRecurrenceException: true);

        var result = await fixture.SearchAsync(new EventListFilter(
            "検索語", EventKindFilter.All, EventSearchRange.Custom, start.DateTime,
            StartDate: start.DateTime, EndDate: start.DateTime.AddDays(3)));

        Assert.Equal(["matching-moved-exception"], result.Events.Select(item => item.Id));
        Assert.False(result.WasRecurrenceExpansionTruncated);
    }

    [Fact]
    public async Task Search_DoesNotReturnNonmatchingExceptionsFromMalformedSeriesFallback()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        var start = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
        await fixture.SaveAsync("malformed-series", start, "series metadata",
            recurrenceJson: "[\"NOT A VALID RECURRENCE RULE\"]", googleEventId: "malformed-remote");
        await fixture.SaveAsync("malformed-exception", start.AddDays(1), "unrelated exception text",
            recurringEventId: "malformed-remote", originalStart: start.AddDays(1), isRecurrenceException: true);

        var result = await fixture.SearchAsync(new EventListFilter(
            "missing term", EventKindFilter.All, EventSearchRange.Custom, start.DateTime,
            StartDate: start.DateTime, EndDate: start.DateTime.AddDays(2)));

        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task Search_UsesStableIdTieBreakForEqualStartAndTitle()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        var start = new DateTimeOffset(2026, 4, 2, 9, 0, 0, TimeSpan.Zero);
        await fixture.SaveAsync("z-event", start, "Same title");
        await fixture.SaveAsync("a-event", start, "Same title");

        var result = await fixture.SearchAsync(new EventListFilter(
            "", EventKindFilter.All, EventSearchRange.Day, start.DateTime));

        Assert.Equal(["a-event", "z-event"], result.Events.Select(item => item.Id));
    }

    [Fact]
    public async Task Search_PropagatesCancellationBeforeRepositoryRead()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service.SearchAsync(
            new EventListFilter("x", EventKindFilter.All, EventSearchRange.Year, new DateTime(2026, 1, 1)),
            fixture.VisibleCalendarIds,
            _ => false,
            cancellation.Token));
    }

    [Fact]
    public async Task CustomRange_BoundsRecurrenceExpansionAndReportsPartialResults()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        var start = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        await fixture.SaveAsync("dense-series", start, "dense",
            recurrenceJson: "[\"RRULE:FREQ=MINUTELY;COUNT=60000\"]");

        var result = await fixture.SearchAsync(new EventListFilter(
            "", EventKindFilter.All, EventSearchRange.Custom, start.DateTime,
            StartDate: start.DateTime, EndDate: start.DateTime.AddDays(60)));

        Assert.True(result.WasRecurrenceExpansionTruncated);
        Assert.Contains(result.Events, item => item.Id == "dense-series" && !item.IsGeneratedOccurrence);
        Assert.True(result.Events.Count < 60_000);
    }

    [Fact]
    public void RecurrenceExpansion_BoundsExclusionRuleWorkToo()
    {
        var start = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var master = new CalendarEvent
        {
            Id = "exrule-master", CalendarId = "primary", Title = "series", Start = start,
            End = start.AddMinutes(1), RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=4\",\"EXRULE:FREQ=MINUTELY;COUNT=5000\"]"
        };

        var result = RecurrenceExpansionService.ExpandForRangeDetailed(
            [master], start, start.AddDays(1), occurrenceBudget: 4);

        Assert.True(result.WasTruncated);
        Assert.Single(result.Events);
        Assert.False(result.Events[0].IsGeneratedOccurrence);
    }

    [Fact]
    public async Task RepositorySearchCandidates_FilterCalendarBeforeMaterializingRows()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        await fixture.SaveAsync("schedule", new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero), "meeting", "visible");
        await fixture.SaveAsync("other-calendar", new DateTimeOffset(2026, 5, 2, 9, 0, 0, TimeSpan.Zero), "meeting", "hidden");
        await fixture.SaveAsync("todo", new DateTimeOffset(2026, 5, 3, 9, 0, 0, TimeSpan.Zero), "meeting", "visible", true);

        var candidates = await fixture.LoadCandidatesAsync(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new HashSet<string>(["visible"], StringComparer.Ordinal));

        Assert.Equal(["schedule", "todo"], candidates.Select(item => item.Id));
    }

    [Fact]
    public async Task SearchPageAsync_DatabasePagesMatchFullSearchOrderAndFilters()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        var start = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < 430; index++)
        {
            await fixture.SaveAsync($"event-{index:D4}", start.AddMinutes(index), index % 2 == 0 ? "Meeting alpha" : "meeting Beta",
                calendarId: index % 3 == 0 ? "hidden" : "visible", isTodoLike: index % 5 == 0,
                description: index % 17 == 0 ? "#holiday" : "notes");
        }

        var filter = new EventListFilter("meeting", EventKindFilter.Schedule, EventSearchRange.Year, start.DateTime);
        var visible = new HashSet<string>(["visible"], StringComparer.Ordinal);
        var full = await fixture.Service.SearchAsync(filter, visible, item => item.Description == "#holiday");
        var first = await fixture.Service.SearchPageAsync(filter, visible, description => description == "#holiday", 0);
        var second = await fixture.Service.SearchPageAsync(filter, visible, description => description == "#holiday", 1, first.SnapshotToken);

        Assert.True(first.IsDatabasePaged);
        Assert.Equal(full.Events.Count, first.TotalCount);
        Assert.Equal(full.Events.Select(item => item.Id), first.Events.Concat(second.Events).Select(item => item.Id));
        Assert.Equal(first.SnapshotToken, second.SnapshotToken);
        Assert.False(second.WasInvalidated);

        var whitespaceCalendarFilter = filter with { CalendarId = " " };
        var whitespaceFull = await fixture.Service.SearchAsync(whitespaceCalendarFilter, visible, item => item.Description == "#holiday");
        var whitespacePage = await fixture.Service.SearchPageAsync(whitespaceCalendarFilter, visible, description => description == "#holiday", 0);
        Assert.Equal(whitespaceFull.Events.Select(item => item.Id).Take(200), whitespacePage.Events.Select(item => item.Id));
        Assert.Equal(whitespaceFull.Events.Count, whitespacePage.TotalCount);
    }

    [Fact]
    public async Task SearchPageAsync_ChangesSnapshotAndResetsToFirstPageAfterEdit()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        var start = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < 220; index++)
            await fixture.SaveAsync($"event-{index:D3}", start.AddMinutes(index), "meeting");
        var filter = new EventListFilter("meeting", EventKindFilter.All, EventSearchRange.Year, start.DateTime);
        var first = await fixture.Service.SearchPageAsync(filter, null, _ => false, 0);
        await fixture.SaveAsync("event-000", start.AddMinutes(500), "changed meeting");
        var stale = await fixture.Service.SearchPageAsync(filter, null, _ => false, 1, first.SnapshotToken);

        Assert.True(stale.WasInvalidated);
        Assert.Equal(0, stale.PageIndex);
        Assert.Equal(-1, stale.Events[0].Start.CompareTo(stale.Events[^1].Start));
    }

    [Fact]
    public async Task SearchPageAsync_ChangesSnapshotAndResetsToFirstPageAfterDelete()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        var start = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < 220; index++)
            await fixture.SaveAsync($"event-{index:D3}", start.AddMinutes(index), "meeting");
        var filter = new EventListFilter("meeting", EventKindFilter.All, EventSearchRange.Year, start.DateTime);
        var first = await fixture.Service.SearchPageAsync(filter, null, _ => false, 0);

        var selected = first.Events[0];
        await fixture.Repository.DeleteEventAsync(selected);
        var stale = await fixture.Service.SearchPageAsync(filter, null, _ => false, 1, first.SnapshotToken);

        Assert.True(stale.WasInvalidated);
        Assert.Equal(0, stale.PageIndex);
        Assert.DoesNotContain(stale.Events, item => item.Id == selected.Id);
        Assert.Equal(219, stale.TotalCount);
    }

    [Fact]
    public async Task SearchPageAsync_UsesExactExpansionFallbackWhenRecurrenceExists()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        var start = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
        await fixture.SaveAsync("regular", start.AddDays(5), "meeting");
        await fixture.SaveAsync("series", start, "meeting series", recurrenceJson: "[\"RRULE:FREQ=DAILY;COUNT=3\"]");
        var filter = new EventListFilter("meeting", EventKindFilter.All, EventSearchRange.Year, start.DateTime);

        var full = await fixture.SearchAsync(filter);
        var page = await fixture.SearchPageAsync(filter, 0);

        Assert.False(page.IsDatabasePaged);
        Assert.Equal(full.Events.Select(item => item.Id), page.Events.Select(item => item.Id));
        Assert.Equal(full.Events.Count, page.TotalCount);
    }

    [Fact]
    public async Task SearchPageAsync_PreservesCurrentCultureTitleAndOrdinalIdTies()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var start = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
            await fixture.SaveAsync("same-z", start, "same");
            await fixture.SaveAsync("same-a", start, "same");
            await fixture.SaveAsync("same-ä", start, "same");
            await fixture.SaveAsync("title-dotless", start, "ıtem");
            await fixture.SaveAsync("title-i", start, "item");
            var filter = new EventListFilter("", EventKindFilter.All, EventSearchRange.Day, start.DateTime);

            var full = await fixture.SearchAsync(filter);
            var page = await fixture.Service.SearchPageAsync(filter, null, _ => false, 0);

            Assert.Equal(full.Events.Select(item => item.Id), page.Events.Select(item => item.Id));
            Assert.Equal(["same-a", "same-z", "same-ä"], page.Events.Where(item => item.Title == "same").Select(item => item.Id));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public async Task SearchPageAsync_ExcludesSoftDeletedEventsLikeFullSearch()
    {
        await using var fixture = await SearchFixture.CreateAsync();
        var start = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
        await fixture.SaveAsync("visible-event", start, "meeting visible");
        await fixture.SaveAsync("deleted-event", start.AddHours(1), "meeting deleted");
        var deleted = Assert.Single(
            await fixture.LoadCandidatesAsync(start.AddDays(-1), start.AddDays(1), ["primary"]),
            item => item.Id == "deleted-event");
        await fixture.Repository.DeleteEventAsync(deleted);
        var filter = new EventListFilter("meeting", EventKindFilter.All, EventSearchRange.Day, start.DateTime);

        var full = await fixture.SearchAsync(filter);
        var page = await fixture.SearchPageAsync(filter, 0);

        Assert.Equal(["visible-event"], full.Events.Select(item => item.Id));
        Assert.Equal(full.Events.Select(item => item.Id), page.Events.Select(item => item.Id));
        Assert.Equal(1, page.TotalCount);
    }

    [Fact]
    public void RecurrenceExpansion_DoesNotAttachExceptionToAnotherCalendarWithTheSameRemoteMasterId()
    {
        var firstStart = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var masterWork = new CalendarEvent
        {
            Id = "work-master-local", GoogleEventId = "shared-master", CalendarId = "work", Title = "Work series",
            Start = firstStart, End = firstStart.AddHours(1), RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]"
        };
        var masterPersonal = new CalendarEvent
        {
            Id = "personal-master-local", GoogleEventId = "shared-master", CalendarId = "personal", Title = "Personal series",
            Start = firstStart, End = firstStart.AddHours(1), RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]"
        };
        var workException = new CalendarEvent
        {
            Id = "work-exception", CalendarId = "work", Title = "Moved work occurrence",
            Start = firstStart.AddHours(3), End = firstStart.AddHours(4), OriginalStart = firstStart,
            RecurringEventId = "shared-master", IsRecurrenceException = true
        };

        var expanded = RecurrenceExpansionService.ExpandForRange(
            [masterWork, masterPersonal, workException],
            firstStart.AddDays(-1),
            firstStart.AddDays(3));

        Assert.Single(expanded, item => item.Id == "work-exception");
        Assert.Contains(expanded, item => item.CalendarId == "personal" && item.Title == "Personal series" && item.Start == firstStart);
        Assert.Contains(expanded, item => item.CalendarId == "work" && item.Title == "Work series" && item.Start == firstStart.AddDays(1));
        Assert.Contains(expanded, item => item.CalendarId == "personal" && item.Title == "Personal series" && item.Start == firstStart.AddDays(1));
    }

    [Fact]
    public void RecurrenceExpansion_ReportsBudgetExceededAndDoesNotReturnPartialSeries()
    {
        var start = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var master = new CalendarEvent
        {
            Id = "budget-master", CalendarId = "work", Title = "Budget series", Start = start,
            End = start.AddHours(1), RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=10\"]"
        };

        var result = RecurrenceExpansionService.ExpandForRangeDetailed(
            [master], start.AddDays(-1), start.AddDays(12), occurrenceBudget: 2);

        Assert.True(result.WasTruncated);
        Assert.Single(result.Events);
        Assert.Equal(master.Id, result.Events[0].Id);
        Assert.False(result.Events[0].IsGeneratedOccurrence);
    }

    private sealed class SearchFixture : IAsyncDisposable
    {
        private readonly string _databasePath;
        private readonly CalendarRepository _repository;

        private SearchFixture(string databasePath, CalendarRepository repository, IReadOnlySet<string>? visibleCalendarIds)
        {
            _databasePath = databasePath;
            _repository = repository;
            VisibleCalendarIds = visibleCalendarIds;
            Service = new CalendarEventSearchService(repository);
        }

        public CalendarEventSearchService Service { get; }
        public IReadOnlySet<string>? VisibleCalendarIds { get; }
        public CalendarRepository Repository => _repository;

        public static async Task<SearchFixture> CreateAsync(IReadOnlySet<string>? visibleCalendarIds = null)
        {
            var databasePath = Path.Combine(Path.GetTempPath(), $"calendar-search-{Guid.NewGuid():N}.db");
            var repository = new CalendarRepository(databasePath);
            await repository.InitializeAsync();
            return new SearchFixture(databasePath, repository, visibleCalendarIds);
        }

        public async Task SaveAsync(
            string id, DateTimeOffset start, string title, string calendarId = "primary", bool isTodoLike = false,
            string? description = null, string? recurrenceJson = null, string? googleEventId = null,
            string? recurringEventId = null, DateTimeOffset? originalStart = null, bool isRecurrenceException = false)
        {
            await _repository.SaveEventAsync(new CalendarEvent
            {
                Id = id,
                GoogleEventId = googleEventId,
                RecurringEventId = recurringEventId,
                OriginalStart = originalStart,
                IsRecurrenceException = isRecurrenceException,
                CalendarId = calendarId,
                Title = title,
                Description = isTodoLike ? TodoMarkerService.BuildTodoMarker("A", 0) : description,
                Start = start,
                End = start.AddHours(1),
                RecurrenceJson = recurrenceJson,
                IsTodoLike = isTodoLike,
                IsDirty = false
            });
        }

        public Task<CalendarEventSearchResult> SearchAsync(EventListFilter filter) => Service.SearchAsync(
            filter,
            VisibleCalendarIds,
            _ => false);

        public Task<CalendarEventSearchPage> SearchPageAsync(EventListFilter filter, int pageIndex, string? snapshot = null) =>
            Service.SearchPageAsync(filter, VisibleCalendarIds, _ => false, pageIndex, snapshot);

        public Task<IReadOnlyList<CalendarEvent>> LoadCandidatesAsync(
            DateTimeOffset start, DateTimeOffset end, IReadOnlyCollection<string> calendarIds) =>
            _repository.LoadEventsAsync(start, end, includeDeleted: true, cancellationToken: default, calendarIds);

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            foreach (var path in new[] { _databasePath, $"{_databasePath}-shm", $"{_databasePath}-wal" })
            {
                if (File.Exists(path)) File.Delete(path);
            }
            return ValueTask.CompletedTask;
        }
    }
}
