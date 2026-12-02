using System.Globalization;

namespace FavGCalSchedulerClone.Core.Services;

/// <summary>Small UI-independent state holder for the current quick-search result page.</summary>
public sealed class QuickSearchPageState
{
    public int PageIndex { get; private set; }
    public int TotalCount { get; private set; }
    public int PageSize { get; private set; } = CalendarEventSearchService.DatabasePageSize;
    public string? SnapshotToken { get; private set; }
    public bool IsDatabasePaged { get; private set; }
    public bool WasRecurrenceExpansionTruncated { get; private set; }
    public bool WasInvalidated { get; private set; }
    public int PageCount => Math.Max(1, (TotalCount + PageSize - 1) / PageSize);
    public bool CanPreviousPage => PageIndex > 0;
    public bool CanNextPage => PageIndex + 1 < PageCount;

    public string RangeText
    {
        get
        {
            if (TotalCount == 0) return "0件";
            var start = PageIndex * PageSize + 1;
            var end = Math.Min(TotalCount, (PageIndex + 1) * PageSize);
            return $"{start.ToString("N0", CultureInfo.InvariantCulture)}–{end.ToString("N0", CultureInfo.InvariantCulture)} / {TotalCount.ToString("N0", CultureInfo.InvariantCulture)}件";
        }
    }

    public string StatusText
    {
        get
        {
            var notes = new List<string>();
            if (WasInvalidated) notes.Add("データ更新のため先頭ページへ戻りました。");
            if (!IsDatabasePaged) notes.Add("繰り返し予定を含むため、正確な展開検索を行っています。");
            if (WasRecurrenceExpansionTruncated) notes.Add("展開上限に達したため一部のみ表示しています。");
            return string.Join(" ", notes);
        }
    }

    public void Apply(CalendarEventSearchPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.PageSize <= 0) throw new ArgumentOutOfRangeException(nameof(page), "Page size must be positive.");
        if (page.TotalCount < 0) throw new ArgumentOutOfRangeException(nameof(page), "Total count cannot be negative.");
        PageIndex = page.PageIndex;
        TotalCount = page.TotalCount;
        PageSize = page.PageSize;
        SnapshotToken = page.SnapshotToken;
        IsDatabasePaged = page.IsDatabasePaged;
        WasRecurrenceExpansionTruncated = page.WasRecurrenceExpansionTruncated;
        WasInvalidated = page.WasInvalidated;
    }

    public void Reset()
    {
        PageIndex = 0;
        TotalCount = 0;
        PageSize = CalendarEventSearchService.DatabasePageSize;
        SnapshotToken = null;
        IsDatabasePaged = false;
        WasRecurrenceExpansionTruncated = false;
        WasInvalidated = false;
    }
}
