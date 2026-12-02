namespace FavGCalSchedulerClone.Core.Services;

/// <summary>UI paging over an already materialized result. This does not provide database paging.</summary>
public sealed class EventSearchPaging<T>
{
    private IReadOnlyList<T> _items = [];

    public EventSearchPaging(int pageSize = 200)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        PageSize = pageSize;
    }

    public int PageSize { get; }
    public int PageIndex { get; private set; }
    public int TotalCount => _items.Count;
    public int PageCount => Math.Max(1, (TotalCount + PageSize - 1) / PageSize);
    public IReadOnlyList<T> CurrentItems => _items.Skip(PageIndex * PageSize).Take(PageSize).ToArray();
    public int FirstItemNumber => TotalCount == 0 ? 0 : PageIndex * PageSize + 1;
    public int LastItemNumber => Math.Min(TotalCount, (PageIndex + 1) * PageSize);
    public bool CanMovePrevious => PageIndex > 0;
    public bool CanMoveNext => PageIndex + 1 < PageCount;

    public void Reset(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = items.ToArray();
        PageIndex = 0;
    }

    public bool MovePrevious()
    {
        if (!CanMovePrevious) return false;
        PageIndex--;
        return true;
    }

    public bool MoveNext()
    {
        if (!CanMoveNext) return false;
        PageIndex++;
        return true;
    }
}
