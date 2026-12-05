using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FavGCalSchedulerClone.App.Commands;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using Microsoft.Win32;

namespace FavGCalSchedulerClone.App.ViewModels;

public sealed partial class MainViewModel
{
    public async Task SaveApplicationSettingsAsync(
        int startupTabIndex,
        bool confirmBeforeDelete,
        bool closeButtonExitsApplication,
        bool defaultNewEventIsAllDay)
    {
        _ = closeButtonExitsApplication;
        var settings = CreateSettingsSnapshot();
        settings.StartupTabIndex = AppSettingsNormalizer.NormalizeTabIndex(startupTabIndex);
        settings.ConfirmBeforeDelete = confirmBeforeDelete;
        settings.DefaultNewEventIsAllDay = defaultNewEventIsAllDay;
        await SaveApplicationSettingsAsync(settings);
    }

    public AppSettings CreateSettingsSnapshot()
    {
        lock (_settingsStateLock)
        {
            return CreateSettingsPersistenceSnapshotUnsafe();
        }
    }

    public async Task SaveApplicationSettingsAsync(AppSettings settings)
    {
        SettingsPersistenceRequest snapshot;
        AppSettings previousSettings;
        var previousOAuthClientJsonPath = OAuthClientJsonPath;
        string savedOAuthClientJsonPath;
        lock (_settingsStateLock)
        {
            previousSettings = CreateSettingsPersistenceSnapshotUnsafe();
            var displayMonth = _settings.DisplayMonth;
            var lastAutomaticSyncAt = _settings.LastAutomaticSyncAt;
            // The settings dialog retains its own mutable instance. Clone it before
            // normalization so later dialog edits cannot mutate the ViewModel state.
            _settings = AppSettingsNormalizer.Normalize(DeepCloneSettings(settings));
            if (!string.Equals(previousSettings.OAuthClientJsonPath, _settings.OAuthClientJsonPath, StringComparison.Ordinal)
                && _settings.GoogleCalendarSyncBinding is { } binding)
            {
                _settings.GoogleCalendarSyncBinding = binding with { RequiresConfirmation = true };
            }
            _settings.DisplayMonth = displayMonth;
            _settings.LastAutomaticSyncAt = lastAutomaticSyncAt;
            snapshot = CreateSettingsPersistenceRequestUnsafe();
            savedOAuthClientJsonPath = _settings.OAuthClientJsonPath ?? "";
        }
        try
        {
            await PersistSettingsAsync(snapshot);
        }
        catch
        {
            lock (_settingsStateLock)
            {
                if (_settingsRevision == snapshot.Revision)
                {
                    _settings = previousSettings;
                }
            }

            throw;
        }

        foreach (var propertyName in new[]
        {
            nameof(StartupTabIndex), nameof(StartupCalendarViewMode), nameof(ReturnToTodayWhenDeactivated),
            nameof(ConfirmBeforeDelete), nameof(DefaultNewEventIsAllDay),
            nameof(HideMainWindowWhileEditingSchedule), nameof(ReuseLastScheduleInput),
            nameof(DefaultScheduleReminderMinutes), nameof(CalendarLabelFontSize),
            nameof(SideListFontSize), nameof(WindowOpacity), nameof(WeekdayHeaders),
            nameof(EnableReminderSound), nameof(ReminderSoundFilePath),
            nameof(ReminderSoundVolume), nameof(EventColorOptions)
        })
        {
            OnPropertyChanged(propertyName);
        }

        OAuthClientJsonPath = savedOAuthClientJsonPath;
        if (!string.Equals(previousOAuthClientJsonPath, savedOAuthClientJsonPath, StringComparison.Ordinal))
        {
            await ReloadAvailableCalendarsAsync();
        }

        await RefreshCalendarAsync();
        Status = "アプリ設定を保存しました。";
    }

    public Task<IReadOnlyList<string>> LoadScheduleTitleHistoryAsync()
        => Task.FromResult(_scheduleTitleHistory);

    public Task<IReadOnlyList<string>> LoadScheduleLocationHistoryAsync()
        => Task.FromResult(_scheduleLocationHistory);

    public async Task ClearScheduleTitleHistoryAsync()
    {
        await _repository.SaveSettingValueAsync(ScheduleTitleHistoryKey, null);
        _scheduleTitleHistory = [];
    }

    public async Task ClearScheduleLocationHistoryAsync()
    {
        await _repository.SaveSettingValueAsync(ScheduleLocationHistoryKey, null);
        _scheduleLocationHistory = [];
    }

    public Task SetOAuthClientJsonPathAsync(string path) =>
        RunExclusiveSyncDataOperationAsync(() => SetOAuthClientJsonPathCoreAsync(path));

    private async Task SetOAuthClientJsonPathCoreAsync(string path)
    {
        var normalizedPath = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
        var previousPublicPath = OAuthClientJsonPath;
        string? previousStoredPath;
        GoogleCalendarSyncBinding? previousStoredBinding;
        SettingsPersistenceRequest? snapshot = null;
        lock (_settingsStateLock)
        {
            previousStoredPath = _settings.OAuthClientJsonPath;
            previousStoredBinding = _settings.GoogleCalendarSyncBinding;
            if (!string.Equals(previousStoredPath, normalizedPath, StringComparison.Ordinal))
            {
                _settings.OAuthClientJsonPath = normalizedPath;
                if (_settings.GoogleCalendarSyncBinding is { } binding)
                {
                    _settings.GoogleCalendarSyncBinding = binding with { RequiresConfirmation = true };
                }
                snapshot = CreateSettingsPersistenceRequestUnsafe();
            }
        }

        OAuthClientJsonPath = normalizedPath ?? "";
        if (snapshot is null)
        {
            return;
        }

        try
        {
            await PersistSettingsAsync(snapshot);
        }
        catch
        {
            var restored = false;
            lock (_settingsStateLock)
            {
                if (_settingsRevision == snapshot.Revision)
                {
                    _settings.OAuthClientJsonPath = previousStoredPath;
                    _settings.GoogleCalendarSyncBinding = previousStoredBinding;
                    restored = true;
                }
            }

            if (restored)
            {
                OAuthClientJsonPath = previousPublicPath;
            }

            throw;
        }

        await ReloadAvailableCalendarsCoreAsync();
    }

    public Task AuthorizeGoogleAsync() => AuthorizeAsync();

    public void SetWindowCommandHandlers(
        Func<Task> showAddScheduleAsync,
        Func<Task> showAddTodoAsync,
        Func<Task> backupAllCalendarsAsync,
        Func<Task> restoreAllCalendarsAsync,
        Func<Task> importFavGCalSchedulerAsync,
        Func<Task> importCsvAsync,
        Func<Task> exportCsvAsync,
        Func<Task> showScheduleListAsync,
        Func<Task> showSearchAsync,
        Func<Task> showSyncDiagnosticsAsync,
        Func<Task> showSettingsAsync,
        Func<Task> showReminderHistoryAsync,
        Func<Task> showAboutAsync,
        Func<Task>? showMonthJumpAsync = null)
    {
        _showAddScheduleAsync = showAddScheduleAsync;
        _showAddTodoAsync = showAddTodoAsync;
        _backupAllCalendarsAsync = backupAllCalendarsAsync;
        _restoreAllCalendarsAsync = restoreAllCalendarsAsync;
        _importFavGCalSchedulerAsync = importFavGCalSchedulerAsync;
        _importCsvAsync = importCsvAsync;
        _exportCsvAsync = exportCsvAsync;
        _showScheduleListAsync = showScheduleListAsync;
        _showSearchAsync = showSearchAsync;
        _showSyncDiagnosticsAsync = showSyncDiagnosticsAsync;
        _showSettingsAsync = showSettingsAsync;
        _showReminderHistoryAsync = showReminderHistoryAsync;
        _showAboutAsync = showAboutAsync;
        _showMonthJumpAsync = showMonthJumpAsync;
    }

    private static Task InvokeWindowCommandAsync(Func<Task>? handler) => handler?.Invoke() ?? Task.CompletedTask;

    private async Task RecordScheduleHistoryAsync(CalendarEvent calendarEvent)
    {
        _scheduleTitleHistory = AddHistoryValue(_scheduleTitleHistory, calendarEvent.Title);
        _scheduleLocationHistory = AddHistoryValue(_scheduleLocationHistory, calendarEvent.Location);
        await _repository.SaveSettingValueAsync(ScheduleTitleHistoryKey, JsonSerializer.Serialize(_scheduleTitleHistory));
        await _repository.SaveSettingValueAsync(ScheduleLocationHistoryKey, JsonSerializer.Serialize(_scheduleLocationHistory));
    }

    private async Task BrowseOAuthClientAsync()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Google OAuth client JSON (*.json)|*.json|All files (*.*)|*.*",
            Title = "Desktop OAuth client JSONを選択"
        };

        if (dialog.ShowDialog() == true)
        {
            await SetOAuthClientJsonPathAsync(dialog.FileName);
            Status = "OAuth client JSONを保存しました。";
        }
    }

    private Task AuthorizeAsync() =>
        RunExclusiveSyncDataOperationAsync(AuthorizeCoreAsync);

    private async Task AuthorizeCoreAsync()
    {
        await SaveOAuthPathAsync();
        var settings = CreateSettingsSnapshot();
        if (string.IsNullOrWhiteSpace(settings.OAuthClientJsonPath))
        {
            Status = "先にOAuth client JSONを設定してください。";
            return;
        }

        Status = "ブラウザーでGoogle認証を続行してください。";
        await _syncService.AuthorizeAsync(settings.OAuthClientJsonPath);
        _eventColorPalette = await _syncService.RefreshEventColorPaletteAsync();
        await ReloadAvailableCalendarsCoreAsync();
        await RefreshCalendarAsync();
        Status = "Google認証が完了しました。";
    }

    public Task ClearTokensAsync() =>
        RunExclusiveSyncDataOperationAsync(ClearTokensCoreAsync);

    private async Task ClearTokensCoreAsync()
    {
        await MarkGoogleBindingForReconfirmationAsync();
        await _syncService.ClearTokensAsync();
        Status = "保存済みGoogleトークンを削除しました。";
    }

    private async Task MarkGoogleBindingForReconfirmationAsync()
    {
        SettingsPersistenceRequest? snapshot = null;
        GoogleCalendarSyncBinding? previous = null;
        lock (_settingsStateLock)
        {
            if (_settings.GoogleCalendarSyncBinding is { } binding && !binding.RequiresConfirmation)
            {
                previous = binding;
                _settings.GoogleCalendarSyncBinding = binding with { RequiresConfirmation = true };
                snapshot = CreateSettingsPersistenceRequestUnsafe();
            }
        }

        if (snapshot is null) return;
        try
        {
            await PersistSettingsAsync(snapshot);
        }
        catch
        {
            lock (_settingsStateLock)
            {
                if (_settingsRevision == snapshot.Revision)
                {
                    _settings.GoogleCalendarSyncBinding = previous;
                }
            }
            throw;
        }
    }

    private async Task SaveOAuthPathAsync()
    {
        SettingsPersistenceRequest snapshot;
        AppSettings previousSettings;
        lock (_settingsStateLock)
        {
            previousSettings = CreateSettingsPersistenceSnapshotUnsafe();
            _settings.OAuthClientJsonPath = string.IsNullOrWhiteSpace(OAuthClientJsonPath) ? null : OAuthClientJsonPath.Trim();
            _settings.VisibleCalendarIds = AvailableCalendars.Where(item => item.IsSelected).Select(item => item.Id).ToList();
            _settings.ActiveCalendarId = ResolveEditorCalendarId();
            snapshot = CreateSettingsPersistenceRequestUnsafe();
        }

        try
        {
            await PersistSettingsAsync(snapshot);
        }
        catch
        {
            lock (_settingsStateLock)
            {
                if (_settingsRevision == snapshot.Revision)
                {
                    _settings = previousSettings;
                }
            }

            throw;
        }
    }

    private async Task<AppSettings> LoadSettingsSafelyAsync()
    {
        try
        {
            return await _repository.LoadSettingsAsync();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            Debug.WriteLine(ex.GetType().FullName);
            _logger?.LogError(ex, "Stored application settings are invalid. Default settings will be used.");
            return new AppSettings();
        }
    }

    private AppSettings CreateSettingsPersistenceSnapshot()
    {
        lock (_settingsStateLock)
        {
            return CreateSettingsPersistenceSnapshotUnsafe();
        }
    }

    private AppSettings CreateSettingsPersistenceSnapshotUnsafe()
        => DeepCloneSettings(_settings);

    // Call only while _settingsStateLock is held and after a state mutation.
    // The revision makes a queued, older snapshot unable to overwrite a newer
    // interactive settings save after it obtains the persistence gate.
    private SettingsPersistenceRequest CreateSettingsPersistenceRequestUnsafe()
        => new(DeepCloneSettings(_settings), ++_settingsRevision);

    private static AppSettings DeepCloneSettings(AppSettings settings)
        => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings)) ?? new AppSettings();

    private async Task PersistSettingsAsync(SettingsPersistenceRequest request)
    {
        await _settingsPersistenceGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // A partial post-restore ViewModel reload makes the in-memory settings
            // snapshot untrustworthy. The UI is locked and a process restart is required,
            // so queued/delayed settings writes must not mutate the already-restored DB.
            if (IsDatabaseRestartRequired)
            {
                return;
            }

            lock (_settingsStateLock)
            {
                if (request.Revision <= _persistedSettingsRevision)
                {
                    return;
                }
            }

            await _repository.SaveSettingsAsync(request.Settings).ConfigureAwait(false);
            lock (_settingsStateLock)
            {
                _persistedSettingsRevision = Math.Max(_persistedSettingsRevision, request.Revision);
            }
        }
        finally
        {
            _settingsPersistenceGate.Release();
        }
    }

    private sealed record SettingsPersistenceRequest(AppSettings Settings, long Revision);

    private static IReadOnlyList<string> DeserializeHistory(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return (JsonSerializer.Deserialize<List<string?>>(json) ?? [])
                .OfType<string>()
                .ToArray();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            Debug.WriteLine(ex.GetType().FullName);
            return [];
        }
    }

    private static IReadOnlyList<string> AddHistoryValue(IReadOnlyList<string> history, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return history;
        }

        return new[] { value.Trim() }
            .Concat(history.Where(item => !string.Equals(item, value.Trim(), StringComparison.OrdinalIgnoreCase)))
            .Take(50)
            .ToArray();
    }
}
