namespace FavGCalSchedulerClone.App.Models;

public sealed record GoogleCalendarInfo(
    string Id,
    string Summary,
    IReadOnlyList<GoogleReminderOverride>? DefaultReminders = null,
    bool IsPrimary = false)
{
    /// <summary>Public OAuth application client ID used for this authenticated client.</summary>
    public string? OAuthClientId { get; init; }
}

public sealed record GoogleReminderOverride(string Method, int Minutes);
