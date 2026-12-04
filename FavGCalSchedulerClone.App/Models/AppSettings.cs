using System.Text.Json.Serialization;

namespace FavGCalSchedulerClone.App.Models;

public sealed class AppSettings
{
    private bool _returnToTodayWhenDeactivated = true;
    private bool _returnToTodayWhenDeactivatedWasSet;

    public string? OAuthClientJsonPath { get; set; }
    public GoogleCalendarSyncBinding? GoogleCalendarSyncBinding { get; set; }
    public string ActiveCalendarId { get; set; } = GoogleCalendarDefaults.PrimaryCalendarId;
    public List<string> VisibleCalendarIds { get; set; } = [];
    public DateTime DisplayMonth { get; set; } = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    public int StartupTabIndex { get; set; }
    public CalendarViewMode StartupCalendarViewMode { get; set; } = CalendarViewMode.Month;
    public int StartupTodoTabIndex { get; set; }
    public bool ReturnToTodayWhenDeactivated
    {
        get => _returnToTodayWhenDeactivated;
        set
        {
            _returnToTodayWhenDeactivated = value;
            _returnToTodayWhenDeactivatedWasSet = true;
        }
    }

    // Compatibility with the temporary feature branch that used the older JSON name.
    // Read the legacy name, but never write it back out. If both names are present,
    // the current property wins regardless of JSON property order.
    [JsonPropertyName("ReturnToTodayOnDeactivate")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyReturnToTodayOnDeactivate
    {
        get => null;
        set
        {
            if (value is bool legacyValue && !_returnToTodayWhenDeactivatedWasSet)
            {
                _returnToTodayWhenDeactivated = legacyValue;
            }
        }
    }

    public bool ConfirmBeforeDelete { get; set; } = true;
    public bool HasShownTrayCloseNotification { get; set; }
    // Compatibility-only facade for callers compiled against older versions.
    // Window close always minimizes to the notification area unless explicit exit is requested.
    [JsonIgnore]
    public bool CloseButtonExitsApplication { get; set; }
    public bool DefaultNewEventIsAllDay { get; set; }
    public bool HideMainWindowWhileEditingSchedule { get; set; }
    public bool ReuseLastScheduleInput { get; set; }
    public int? DefaultScheduleReminderMinutes { get; set; }
    public int CalendarLabelFontSizeIndex { get; set; } = 2;
    public int SideListFontSizeIndex { get; set; } = 2;
    public WeekdayDisplayType WeekdayDisplayType { get; set; } = WeekdayDisplayType.EnglishShort;
    public bool WeekStartsOnMonday { get; set; }
    public int WindowOpacity { get; set; } = 255;
    public int IncompleteTodoDisplayPeriodMonths { get; set; }
    public int CompletedTodoDisplayPeriodMonths { get; set; }
    public bool EnableReminderSound { get; set; }
    public string? ReminderSoundFilePath { get; set; }
    public int ReminderSoundVolume { get; set; } = 50;
    public bool UseWindowsToastNotifications { get; set; } = true;
    public bool ShowMessageBoxAfterToastNotification { get; set; } = true;
    public bool AdoptGoogleEmailRemindersAsLocalNotifications { get; set; }
    public DateTimeOffset? ToastVerifiedAt { get; set; }
    public string? ToastVerifiedAumid { get; set; }
    public string? ToastVerifiedExecutablePath { get; set; }
    public bool SyncAfterLocalChange { get; set; }
    public int? AutomaticSyncIntervalMinutes { get; set; }
    public DateTimeOffset? LastManualSyncAt { get; set; }
    public DateTimeOffset? LastAutomaticSyncAt { get; set; }
    public bool ShowSyncPreviewBeforeManualSync { get; set; }
    public bool EnableSyncDiagnostics { get; set; }
    public SyncConflictPolicy SyncConflictPolicy { get; set; } = SyncConflictPolicy.SkipLocalDirty;
    public List<EventColorSetting> EventColorSettings { get; set; } = [];
}

public sealed record GoogleCalendarSyncBinding(
    string BindingId,
    string PrimaryCalendarId,
    DateTimeOffset ConfirmedAtUtc,
    bool RequiresConfirmation = false)
{
    /// <summary>OAuth public client ID associated with this binding. Null denotes a legacy/unverified binding.</summary>
    public string? OAuthClientId { get; init; }
}

public enum GoogleCalendarBindingIssue
{
    ConfirmationRequired,
    ReconfirmationRequired,
    Mismatch,
    Unverifiable
}

public sealed class GoogleCalendarBindingException(
    GoogleCalendarBindingIssue issue,
    GoogleCalendarInfo? candidate = null,
    Exception? innerException = null)
    : InvalidOperationException(issue switch
    {
        GoogleCalendarBindingIssue.ConfirmationRequired => "このデータベースとGoogleアカウントの対応が未確認です。同期前に画面で確認してください。",
        GoogleCalendarBindingIssue.ReconfirmationRequired => "OAuth設定またはバックアップが変更されたため、同じGoogleアカウントであることの再確認が必要です。",
        GoogleCalendarBindingIssue.Mismatch => "確認済みのGoogleアカウントと現在のアカウントが異なります。このデータベースからの同期を停止しました。",
        _ => "Googleの実primary calendar IDを確認できないため同期を停止しました。"
    }, innerException)
{
    public GoogleCalendarBindingIssue Issue { get; } = issue;
    public GoogleCalendarInfo? Candidate { get; } = candidate;
}

public sealed class EventColorSetting
{
    public string ColorId { get; set; } = "";
    public string? Label { get; set; }
    public bool IsEnabled { get; set; } = true;
}

public enum WeekdayDisplayType
{
    EnglishFull,
    EnglishShort,
    JapaneseShort
}

public enum SyncConflictPolicy
{
    SkipLocalDirty,
    PreferLocal,
    PreferGoogle
}
