namespace FavGCalSchedulerClone.Core.Services;

public sealed record TextFieldMergeResult(
    string? Title,
    string? Location,
    string? Description,
    IReadOnlyList<string> ConflictingFields)
{
    public bool HasConflicts => ConflictingFields.Count > 0;
}

/// <summary>
/// Pure three-way merge for independent text fields. It deliberately does not merge
/// recurrence, date/time, ToDo metadata, reminders, deletion, or calendar identity.
/// </summary>
public static class ThreeWayTextMerge
{
    public static TextFieldMergeResult Merge(
        string? baseTitle,
        string? localTitle,
        string? remoteTitle,
        string? baseLocation,
        string? localLocation,
        string? remoteLocation,
        string? baseDescription,
        string? localDescription,
        string? remoteDescription)
    {
        var conflicts = new List<string>();
        var title = MergeField("Title", baseTitle, localTitle, remoteTitle, conflicts);
        var location = MergeField("Location", baseLocation, localLocation, remoteLocation, conflicts);
        var description = MergeField("Description", baseDescription, localDescription, remoteDescription, conflicts);
        return new TextFieldMergeResult(title, location, description, conflicts);
    }

    private static string? MergeField(
        string name,
        string? baseValue,
        string? localValue,
        string? remoteValue,
        ICollection<string> conflicts)
    {
        var localChanged = !string.Equals(localValue, baseValue, StringComparison.Ordinal);
        var remoteChanged = !string.Equals(remoteValue, baseValue, StringComparison.Ordinal);
        if (localChanged && remoteChanged)
        {
            if (string.Equals(localValue, remoteValue, StringComparison.Ordinal)) return localValue;
            conflicts.Add(name);
            return localValue;
        }

        return localChanged ? localValue : remoteValue;
    }
}
