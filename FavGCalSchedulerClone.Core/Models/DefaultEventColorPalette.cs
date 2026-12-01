namespace FavGCalSchedulerClone.App.Models;

public static class DefaultEventColorPalette
{
    public static IReadOnlyDictionary<string, EventDisplayColors> All { get; } = new Dictionary<string, EventDisplayColors>(StringComparer.Ordinal)
    {
        ["1"] = new("#A4BDFC", "#1D1D1D"), ["2"] = new("#7AE7BF", "#1D1D1D"),
        ["3"] = new("#DBADFF", "#1D1D1D"), ["4"] = new("#FF887C", "#1D1D1D"),
        ["5"] = new("#FBD75B", "#1D1D1D"), ["6"] = new("#FFB878", "#1D1D1D"),
        ["7"] = new("#46D6DB", "#1D1D1D"), ["8"] = new("#E1E1E1", "#1D1D1D"),
        ["9"] = new("#5484ED", "#FFFFFF"), ["10"] = new("#51B749", "#FFFFFF"),
        ["11"] = new("#DC2127", "#FFFFFF")
    };
}
