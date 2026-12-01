using System.Text.RegularExpressions;
using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.App.Services;

internal static partial class TodoMarkerService
{
    public static bool IsTodoLike(CalendarEvent calendarEvent) =>
        TodoRegex().IsMatch($"{calendarEvent.Title} {calendarEvent.Description}");

    public static TodoMetadata? GetTodoMetadata(CalendarEvent calendarEvent)
    {
        var match = TodoRegex().Match($"{calendarEvent.Title} {calendarEvent.Description}");
        if (!match.Success)
        {
            return null;
        }

        var priority = match.Groups["priority"].Success && !string.IsNullOrWhiteSpace(match.Groups["priority"].Value)
            ? match.Groups["priority"].Value.ToUpperInvariant()
            : "";
        var progress = int.Parse(match.Groups["progress"].Value);
        return new TodoMetadata(priority, Math.Clamp(progress, 0, 100));
    }

    public static bool IsTodoDone(CalendarEvent calendarEvent) =>
        GetTodoMetadata(calendarEvent)?.IsDone == true;

    public static string BuildTodoMarker(string? priority, int progress)
    {
        var normalizedPriority = string.IsNullOrWhiteSpace(priority) ? "" : priority.Trim()[0].ToString().ToUpperInvariant();
        if (normalizedPriority.Length > 0 && (normalizedPriority[0] < 'A' || normalizedPriority[0] > 'F'))
        {
            normalizedPriority = "";
        }

        return $"#todo{normalizedPriority}{Math.Clamp(progress, 0, 100)}%";
    }

    public static string UpdateTodoMarker(string? text, string? priority, int progress)
    {
        var marker = BuildTodoMarker(priority, progress);
        var body = GetTodoBodyForEditing(text);
        return body.Length == 0 ? marker : $"{marker}{Environment.NewLine}{body}";
    }

    public static (string Title, string Description) UpdateTodoFields(string? title, string? description, string? priority, int progress)
    {
        var marker = BuildTodoMarker(priority, progress);
        var updatedTitle = title ?? "";
        var updatedDescription = description ?? "";
        var hadMarker = TodoRegex().IsMatch(updatedTitle) || TodoRegex().IsMatch(updatedDescription);
        if (!hadMarker)
        {
            updatedDescription = UpdateTodoMarker(updatedDescription, priority, progress);
        }
        else
        {
            updatedTitle = TodoRegex().Replace(updatedTitle, marker);
            updatedDescription = TodoRegex().Replace(updatedDescription, marker);
        }

        return (updatedTitle, updatedDescription);
    }

    public static string GetTodoBodyForEditing(string? text)
    {
        var source = text ?? "";
        var marker = TodoRegex().Match(source);
        var body = source;
        foreach (Match match in TodoRegex().Matches(source).Reverse())
        {
            var start = match.Index;
            var length = match.Length;
            if (start > 0 && source[start - 1] == ' ')
            {
                start--;
                length++;
            }

            body = body.Remove(start, length);
        }

        if (!marker.Success || marker.Index != 0)
        {
            return body;
        }

        if (body.StartsWith("\r\n", StringComparison.Ordinal))
        {
            return body[2..];
        }

        if (body.StartsWith('\r') || body.StartsWith('\n') || body.StartsWith(' '))
        {
            return body[1..];
        }

        return body;
    }

    [GeneratedRegex(@"#todo(?<priority>[A-Fa-f])?(?<progress>\d{1,3})%", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex TodoRegex();
}
