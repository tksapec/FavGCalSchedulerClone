namespace FavGCalSchedulerClone.App.Models;

/// <summary>Persistent status shown while a calendar snapshot omits recurrence instances at its display budget.</summary>
public sealed class CalendarDisplayExpansionStatus
{
    public const string PartialDisplayMessage = "一部の繰り返し予定は上限のため未表示です。";

    public bool IsPartial { get; private set; }
    public string WarningText => IsPartial ? PartialDisplayMessage : string.Empty;

    public bool Update(bool wasTruncated)
    {
        if (IsPartial == wasTruncated)
        {
            return false;
        }

        IsPartial = wasTruncated;
        return true;
    }
}
