using System.Text.RegularExpressions;
using System.Windows.Media;
using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.App.Services;

public static partial class TagService
{
    public const string DefaultDisplayColor = "#FFFFFF";
    public const string DefaultDisplayForegroundColor = "#111827";

    public static IReadOnlyDictionary<string, EventDisplayColors> DefaultEventColorPalette => FavGCalSchedulerClone.App.Models.DefaultEventColorPalette.All;

    public static IReadOnlyList<CalendarTag> DefaultTags => DefaultCalendarTags.All;

    public static IReadOnlyList<string> ExtractTags(string? title, string? description)
    {
        return (description ?? "")
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => TagLineRegex().IsMatch(line))
            .Where(IsSupportedDayDirectiveTag)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static bool IsHoliday(CalendarEvent calendarEvent) =>
        ExtractTags(null, calendarEvent.Description)
            .Any(x => string.Equals(x, "#holiday", StringComparison.OrdinalIgnoreCase));

    public static bool IsWorkday(CalendarEvent calendarEvent) =>
        ExtractTags(null, calendarEvent.Description)
            .Any(x => string.Equals(x, "#workday", StringComparison.OrdinalIgnoreCase));

    public static bool IsDayCellDirective(CalendarEvent calendarEvent) =>
        IsDayCellDirectiveDescription(calendarEvent.Description);

    public static bool IsDayCellDirectiveDescription(string? description)
    {
        var tags = ExtractTags(null, description);
        return tags.Any(tag => string.Equals(tag, "#holiday", StringComparison.OrdinalIgnoreCase)
            || string.Equals(tag, "#workday", StringComparison.OrdinalIgnoreCase));
    }

    public static bool HasWorkdayOverride(IEnumerable<CalendarEvent> events, DateTime date) =>
        events.Any(e => IsWorkday(e) && DateRangeHelper.OccursOn(e, date));

    public static bool HasHolidayWithoutWorkdayOverride(IEnumerable<CalendarEvent> events, DateTime date)
    {
        var eventsOnDate = events.Where(e => DateRangeHelper.OccursOn(e, date)).ToArray();
        return eventsOnDate.Any(IsHoliday) && !eventsOnDate.Any(IsWorkday);
    }

    public static bool IsTodoLike(CalendarEvent calendarEvent) => TodoMarkerService.IsTodoLike(calendarEvent);

    public static TodoMetadata? GetTodoMetadata(CalendarEvent calendarEvent)
    {
        return TodoMarkerService.GetTodoMetadata(calendarEvent);
    }

    public static bool IsTodoDone(CalendarEvent calendarEvent) =>
        TodoMarkerService.IsTodoDone(calendarEvent);

    public static string BuildTodoMarker(string? priority, int progress) =>
        TodoMarkerService.BuildTodoMarker(priority, progress);

    public static string UpdateTodoMarker(string? text, string? priority, int progress) =>
        TodoMarkerService.UpdateTodoMarker(text, priority, progress);

    public static (string Title, string Description) UpdateTodoFields(string? title, string? description, string? priority, int progress) =>
        TodoMarkerService.UpdateTodoFields(title, description, priority, progress);

    public static string GetTodoBodyForEditing(string? text) =>
        TodoMarkerService.GetTodoBodyForEditing(text);

    public static EventDisplayColors ResolveDisplayColors(
        CalendarEvent calendarEvent,
        IReadOnlyDictionary<string, EventDisplayColors>? eventColorPalette = null)
    {
        if (!string.IsNullOrWhiteSpace(calendarEvent.ColorId))
        {
            if (eventColorPalette is not null
                && eventColorPalette.TryGetValue(calendarEvent.ColorId, out var cachedColor)
                && cachedColor is not null)
            {
                return EnsureReadableForeground(cachedColor);
            }

            if (DefaultEventColorPalette.TryGetValue(calendarEvent.ColorId, out var fallbackColor))
            {
                return EnsureReadableForeground(fallbackColor);
            }
        }

        return new EventDisplayColors(DefaultDisplayColor, DefaultDisplayForegroundColor);
    }

    public static EventDisplayColors ResolveSelectedDisplayColors(string background, string foreground)
    {
        if (string.Equals(background, DefaultDisplayColor, StringComparison.OrdinalIgnoreCase))
        {
            return new EventDisplayColors("#DBEAFE", "#1E3A8A");
        }

        if (!TryParseColor(background, out var color))
        {
            return new EventDisplayColors(background, foreground);
        }

        var selected = Color.FromRgb(
            (byte)Math.Round(color.R * 0.84),
            (byte)Math.Round(color.G * 0.84),
            (byte)Math.Round(color.B * 0.84));
        var selectedBackground = $"#{selected.R:X2}{selected.G:X2}{selected.B:X2}";
        return EnsureReadableForeground(new EventDisplayColors(selectedBackground, foreground));
    }

    private static EventDisplayColors EnsureReadableForeground(EventDisplayColors colors)
    {
        if (!TryParseColor(colors.Background, out var background) || background.A != 255
            || !TryParseColor(colors.Foreground, out var foreground) || foreground.A != 255)
            return colors;

        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color color) =>
            0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        static double Ratio(Color first, Color second)
        {
            var a = Luminance(first);
            var b = Luminance(second);
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }

        if (Ratio(background, foreground) >= 4.5) return colors;
        if (TryParseColor(DefaultDisplayForegroundColor, out var dark) && Ratio(background, dark) >= 4.5)
            return new EventDisplayColors(colors.Background, DefaultDisplayForegroundColor);
        return new EventDisplayColors(colors.Background,
            Ratio(background, Colors.Black) >= Ratio(background, Colors.White) ? "#000000" : "#FFFFFF");
    }

    private static bool TryParseColor(string background, out Color color)
    {
        try
        {
            var parsed = ColorConverter.ConvertFromString(background);
            if (parsed is Color parsedColor)
            {
                color = parsedColor;
                return true;
            }
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
        }

        color = default;
        return false;
    }

    private static bool IsSupportedDayDirectiveTag(string tagName) =>
        tagName.Equals("#holiday", StringComparison.OrdinalIgnoreCase)
        || tagName.Equals("#workday", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^#[\p{L}\p{N}_%-]+$", RegexOptions.Compiled)]
    private static partial Regex TagLineRegex();

}
