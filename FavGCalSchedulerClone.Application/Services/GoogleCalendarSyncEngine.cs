using System.Diagnostics;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Repositories;
using FavGCalSchedulerClone.Core.Services;
using Google;
using Google.Apis.Calendar.v3.Data;

namespace FavGCalSchedulerClone.App.Services;

public class GoogleCalendarSyncEngine
{
    private const string EventColorPaletteSettingKey = "google-event-color-palette";
    private const string SyncLastResultKey = "sync:last-result";
    private const string SyncHistoryKey = "sync:history";
    private const string SyncLastFailuresKey = "sync:last-failures";
    private const string CreateMarkerPropertyKey = "favgcalschedulerclone_operation_marker";
    private const int MaxSyncHistoryCount = 20;
    private readonly ICalendarSyncRepository _repository;
    private readonly IGoogleCalendarApi _googleCalendarApi;
    private readonly IAppLogger? _logger;

    public GoogleCalendarSyncEngine(ICalendarSyncRepository repository, IGoogleCalendarApi googleCalendarApi, IAppLogger? logger = null)
    {
        _repository = repository;
        _googleCalendarApi = googleCalendarApi;
        _logger = logger;
    }

    public async Task AuthorizeAsync(string clientJsonPath, CancellationToken cancellationToken = default)
    {
        _ = await _googleCalendarApi.CreateClientAsync(clientJsonPath, cancellationToken);
    }

    public async Task<IReadOnlyList<GoogleCalendarInfo>> ListCalendarsAsync(string clientJsonPath, CancellationToken cancellationToken = default)
    {
        var client = await _googleCalendarApi.CreateClientAsync(clientJsonPath, cancellationToken);
        return await client.ListCalendarsAsync(cancellationToken);
    }

    public async Task<GoogleCalendarInfo> GetPrimaryCalendarCandidateAsync(string clientJsonPath, CancellationToken cancellationToken = default)
    {
        var client = await _googleCalendarApi.CreateClientAsync(clientJsonPath, cancellationToken);
        return await GetVerifiablePrimaryCalendarAsync(client, cancellationToken);
    }

    private static async Task<IReadOnlyDictionary<string, IReadOnlyList<GoogleReminderOverride>>> LoadCalendarReminderDefaultsAsync(
        IGoogleCalendarClient client,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await client.ListCalendarsAsync(cancellationToken))
                .ToDictionary(
                    item => item.Id,
                    item => item.DefaultReminders ?? [],
                    StringComparer.Ordinal);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Error details are recorded in sync diagnostics by the caller.
            return new Dictionary<string, IReadOnlyList<GoogleReminderOverride>>(StringComparer.Ordinal);
        }
    }

    private static IReadOnlyList<GoogleReminderOverride>? GetDefaultReminders(
        IReadOnlyDictionary<string, IReadOnlyList<GoogleReminderOverride>> reminderDefaults,
        string calendarId)
    {
        return reminderDefaults.TryGetValue(calendarId, out var reminders) ? reminders : null;
    }

    public async Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadCachedEventColorPaletteAsync()
    {
        var serialized = await _repository.LoadSettingValueAsync(EventColorPaletteSettingKey);
        if (string.IsNullOrWhiteSpace(serialized))
        {
            return DefaultEventColorPalette.All;
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, EventDisplayColors>>(serialized)
                ?? DefaultEventColorPalette.All;
        }
        catch (JsonException)
        {
            return DefaultEventColorPalette.All;
        }
    }

    public async Task<IReadOnlyDictionary<string, EventDisplayColors>> RefreshEventColorPaletteAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            var palette = await _googleCalendarApi.LoadEventColorPaletteAsync(cancellationToken);
            if (palette.Count > 0)
            {
                await _repository.SaveSettingValueAsync(EventColorPaletteSettingKey, JsonSerializer.Serialize(palette));
                return palette;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // A palette lookup failure must not prevent local display or synchronization.
        }

        return await LoadCachedEventColorPaletteAsync();
    }

    public Task ClearTokensAsync()
    {
        return _googleCalendarApi.ClearTokensAsync();
    }

    public Task<SyncResult> SyncAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        return SyncAsync(settings, refreshReminderMetadataAfterSync: false, cancellationToken);
    }

    [Obsolete("Untrusted conflict overrides now require an approval created from the exact reviewed SyncPreview.")]
    public Task<SyncResult> SyncAsync(
        AppSettings settings,
        bool refreshReminderMetadataAfterSync,
        CancellationToken cancellationToken,
        bool allowUntrustedConflictPolicyOverride)
    {
        if (allowUntrustedConflictPolicyOverride)
        {
            return Task.FromException<SyncResult>(new InvalidOperationException(
                "A boolean cannot authorize sync conflicts. Create an approval from the confirmed preview."));
        }

        return SyncAsync(settings, refreshReminderMetadataAfterSync, cancellationToken, previewApproval: null);
    }

    public async Task<SyncResult> SyncAsync(
        AppSettings settings,
        bool refreshReminderMetadataAfterSync,
        CancellationToken cancellationToken = default,
        SyncPreviewApproval? previewApproval = null)
    {
        var approvedConflicts = ConsumeValidApproval(previewApproval, settings);
        var startedAt = DateTimeOffset.Now;
        EnsureOAuthSettings(settings);

        var client = await CreateBoundClientAsync(settings, cancellationToken);
        var reminderDefaults = await LoadCalendarReminderDefaultsAsync(client, cancellationToken);
        var pushed = 0;
        var pulled = 0;
        var skipped = 0;
        var conflicts = 0;
        var failed = 0;
        var deleted = 0;
        var recreated = 0;
        var failures = new List<SyncFailureDiagnostic>();

        foreach (var calendarId in await ResolveTargetCalendarIdsAsync(settings))
        {
            if (!await EnsureCalendarIdentityUniqueAsync(calendarId, settings.GoogleCalendarSyncBinding!.PrimaryCalendarId, failures))
            {
                failed++;
                continue;
            }

            var syncToken = await _repository.GetSyncTokenAsync(calendarId);
            var dirtyEvents = (await _repository.LoadDirtyEventsAsync())
                .Where(item => string.Equals(item.CalendarId, calendarId, StringComparison.Ordinal)).ToArray();
            if (!await RecoverUncertainCreatesBeforePullAsync(client, calendarId,
                    settings.GoogleCalendarSyncBinding!.BindingId, settings.GoogleCalendarSyncBinding.PrimaryCalendarId,
                    dirtyEvents, failures, cancellationToken))
            {
                failed++;
                continue;
            }
            dirtyEvents = (await _repository.LoadDirtyEventsAsync())
                .Where(item => string.Equals(item.CalendarId, calendarId, StringComparison.Ordinal)).ToArray();
            var unresolvedCreates = await GetUnlinkedDirtyNormalEventsAsync(dirtyEvents);
            if (unresolvedCreates.Length > 0)
            {
                failures.AddRange(CreateAmbiguousCreateDiagnostics(calendarId, unresolvedCreates));
                failed += unresolvedCreates.Length;
                continue;
            }

            var resolved = await ResolveSyncPlanAsync(client, calendarId, dirtyEvents, syncToken,
                settings.SyncConflictPolicy, isPreview: false, failures, cancellationToken);
            if (!resolved.Delta.Success)
            {
                failed++;
                continue;
            }

            var execution = await ExecuteSyncPlanAsync(
                client,
                calendarId,
                settings.GoogleCalendarSyncBinding!.BindingId,
                settings.GoogleCalendarSyncBinding.PrimaryCalendarId,
                settings.SyncConflictPolicy,
                resolved.Plan,
                failures,
                reminderDefaults,
                settings.AdoptGoogleEmailRemindersAsLocalNotifications,
                cancellationToken,
                approvedConflicts);
            pushed += execution.Pushed;
            pulled += execution.Pulled;
            skipped += execution.Skipped;
            conflicts += execution.Conflicts;
            failed += resolved.FailedLocalIds.Count + execution.Failed;
            deleted += execution.Deleted;
            recreated += execution.Recreated;

            if (resolved.FailedLocalIds.Count == 0 && execution.Failed == 0 && execution.Skipped == 0)
            {
                await _repository.SaveSyncTokenAsync(calendarId, resolved.Delta.NextSyncToken);
            }
        }

        var reminderRefreshMessage = string.Empty;
        if (refreshReminderMetadataAfterSync)
        {
            try
            {
                var now = DateTimeOffset.Now;
                var reminderRefresh = await RefreshRemoteEventsAndReminderMetadataCoreAsync(
                    client,
                    reminderDefaults,
                    settings,
                    now.AddDays(-1),
                    now.AddDays(30),
                    cancellationToken);
                reminderRefreshMessage = $" / Google通知設定再取得: {reminderRefresh.TotalAffected} 件";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var guidance = GoogleSyncFailureClassifier.Classify(ex, "Pull");
                reminderRefreshMessage = $" / Google通知設定再取得失敗: {guidance.Message}";
                failures.Add(new SyncFailureDiagnostic(
                    DateTimeOffset.Now,
                    "Google通知設定再取得",
                    DateTimeOffset.Now,
                    string.Empty,
                    string.Empty,
                    null,
                    "Google通知設定再取得",
                    "ReminderMetadataRefresh",
                    guidance.Message,
                    null,
                    null,
                    guidance.Message,
                    Direction: "Pull",
                    FailureCategory: guidance.Category));
            }
        }

        var result = new SyncResult(
            pushed,
            pulled,
            skipped,
            conflicts,
            failed,
            deleted,
            recreated,
            startedAt,
            DateTimeOffset.Now,
            $"送信 {pushed} / 取得 {pulled} / スキップ {skipped} / 競合 {conflicts} / 失敗 {failed} / 削除 {deleted} / 再作成 {recreated}");
        if (!string.IsNullOrWhiteSpace(reminderRefreshMessage))
        {
            result = result with { Message = result.Message + reminderRefreshMessage };
        }

        await SaveFailureDiagnosticsAsync(failures);
        await SaveSyncResultAsync(result, settings.EnableSyncDiagnostics);
        return result;
    }

    private static HashSet<SyncConflictApprovalItem> ConsumeValidApproval(
        SyncPreviewApproval? approval,
        AppSettings settings)
    {
        if (approval is null || !approval.TryConsume())
        {
            return [];
        }

        var bindingId = settings.GoogleCalendarSyncBinding?.BindingId;
        if (string.IsNullOrWhiteSpace(bindingId)
            || !string.Equals(approval.AccountBindingId, bindingId, StringComparison.Ordinal)
            || approval.ConflictPolicy != settings.SyncConflictPolicy
            || settings.SyncConflictPolicy == SyncConflictPolicy.SkipLocalDirty)
        {
            return [];
        }

        return approval.Items.ToHashSet();
    }

    public async Task<SyncResult> SyncDirtyEventsAsync(
        AppSettings settings,
        IReadOnlySet<string> localIds,
        CancellationToken cancellationToken = default,
        SyncPreviewApproval? previewApproval = null)
    {
        var approvedConflicts = ConsumeValidApproval(previewApproval, settings);
        var startedAt = DateTimeOffset.Now;
        EnsureOAuthSettings(settings);

        if (localIds.Count == 0)
        {
            return SyncResult.Empty("再同期対象がありません。");
        }

        var client = await CreateBoundClientAsync(settings, cancellationToken);
        var reminderDefaults = await LoadCalendarReminderDefaultsAsync(client, cancellationToken);
        var failures = new List<SyncFailureDiagnostic>();
        var pushed = 0;
        var pulled = 0;
        var skipped = 0;
        var conflicts = 0;
        var failed = 0;
        var deleted = 0;
        var recreated = 0;
        var dirtyEvents = await _repository.LoadDirtyEventsAsync();
        var targetCalendars = dirtyEvents
            .Where(item => localIds.Contains(item.Id))
            .Select(item => item.CalendarId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        foreach (var calendarId in targetCalendars)
        {
            if (!await EnsureCalendarIdentityUniqueAsync(calendarId, settings.GoogleCalendarSyncBinding!.PrimaryCalendarId, failures))
            {
                failed++;
                continue;
            }

            var calendarDirty = dirtyEvents
                .Where(item => string.Equals(item.CalendarId, calendarId, StringComparison.Ordinal))
                .ToArray();
            if (!await RecoverUncertainCreatesBeforePullAsync(client, calendarId,
                    settings.GoogleCalendarSyncBinding!.BindingId, settings.GoogleCalendarSyncBinding.PrimaryCalendarId,
                    calendarDirty, failures, cancellationToken))
            {
                failed++;
                continue;
            }
            calendarDirty = (await _repository.LoadDirtyEventsAsync())
                .Where(item => string.Equals(item.CalendarId, calendarId, StringComparison.Ordinal)).ToArray();
            var unresolvedCreates = await GetUnlinkedDirtyNormalEventsAsync(calendarDirty);
            if (unresolvedCreates.Length > 0)
            {
                var selectedAmbiguous = unresolvedCreates.Where(item => localIds.Contains(item.Id)).ToArray();
                failures.AddRange(CreateAmbiguousCreateDiagnostics(calendarId, selectedAmbiguous));
                failed += unresolvedCreates.Length;
                continue;
            }

            var selectedDirty = calendarDirty
                .Where(item => item.CalendarId == calendarId && localIds.Contains(item.Id))
                .ToArray();
            var remoteLookup = await LoadRemoteEventsForDirtyAsync(client, calendarId, selectedDirty, failures, cancellationToken);
            var executableDirty = selectedDirty
                .Where(item => !remoteLookup.FailedLocalIds.Contains(item.Id))
                .ToArray();
            var plan = AnnotateTodoReminderCleanup(
                BuildSyncPlan(executableDirty, remoteLookup.Events, settings.SyncConflictPolicy, RemoteSyncMode.Incremental),
                executableDirty);
            var execution = await ExecuteSyncPlanAsync(
                client,
                calendarId,
                settings.GoogleCalendarSyncBinding!.BindingId,
                settings.GoogleCalendarSyncBinding.PrimaryCalendarId,
                settings.SyncConflictPolicy,
                plan,
                failures,
                reminderDefaults,
                settings.AdoptGoogleEmailRemindersAsLocalNotifications,
                cancellationToken,
                approvedConflicts);
            pushed += execution.Pushed;
            pulled += execution.Pulled;
            skipped += execution.Skipped;
            conflicts += execution.Conflicts;
            failed += remoteLookup.FailedLocalIds.Count + execution.Failed;
            deleted += execution.Deleted;
            recreated += execution.Recreated;
        }

        var result = new SyncResult(
            pushed,
            pulled,
            skipped,
            conflicts,
            failed,
            deleted,
            recreated,
            startedAt,
            DateTimeOffset.Now,
            $"選択対象の再同期: 送信 {pushed} / 失敗 {failed} / 削除 {deleted} / 再作成 {recreated}");
        await SaveFailureDiagnosticsAsync(failures, localIds);
        await SaveSyncResultAsync(result, settings.EnableSyncDiagnostics);
        return result;
    }

    [Obsolete("Untrusted conflict overrides now require an approval created from the exact reviewed SyncPreview.")]
    public Task<SyncResult> SyncDirtyEventsAsync(
        AppSettings settings,
        IReadOnlySet<string> localIds,
        CancellationToken cancellationToken,
        bool allowUntrustedConflictPolicyOverride)
    {
        if (allowUntrustedConflictPolicyOverride)
        {
            return Task.FromException<SyncResult>(new InvalidOperationException(
                "A boolean cannot authorize sync conflicts. Create an approval from the confirmed preview."));
        }

        return SyncDirtyEventsAsync(settings, localIds, cancellationToken, previewApproval: null);
    }

    public async Task<SyncResult> DiscardLocalChangesAsync(AppSettings settings, IReadOnlySet<string> localIds, CancellationToken cancellationToken = default)
    {
        var startedAt = DateTimeOffset.Now;
        EnsureOAuthSettings(settings);

        var client = await CreateBoundClientAsync(settings, cancellationToken);
        var reminderDefaults = await LoadCalendarReminderDefaultsAsync(client, cancellationToken);
        var restored = 0;
        var deleted = 0;
        var failed = 0;
        var failures = new List<SyncFailureDiagnostic>();

        foreach (var localId in localIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var localEvent = await _repository.FindEventByIdAsync(localId);
            if (localEvent is null || !localEvent.IsDirty)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(localEvent.GoogleEventId))
            {
                if ((await _repository.LoadSyncCreateOperationsAsync(localEvent.Id)).Count > 0)
                {
                    failed++;
                    failures.Add(CreateOperationRecoveryDiagnostic(localEvent.CalendarId, localEvent.Id,
                        "新規作成intentがある予定は送信済みの可能性があるため、通常のローカル変更破棄では削除しません。同期センターで登録状態を確認してください。"));
                    continue;
                }

                if (!localEvent.IsDeleted)
                {
                    if (await _repository.TryHardDeleteEventAsync(localEvent))
                    {
                        deleted++;
                    }
                    else
                    {
                        failed++;
                        failures.Add(CreateFailureDiagnostic(localEvent, "ローカル変更破棄", new InvalidOperationException("破棄処理中にローカル予定が変更されました。"), "新しいローカル変更を保持しました。"));
                    }
                }
                else
                {
                    await _repository.MarkSyncedAsync(localEvent);
                    restored++;
                }

                continue;
            }

            try
            {
                var googleEvent = await client.GetEventAsync(localEvent.CalendarId, localEvent.GoogleEventId, cancellationToken);
                if (string.Equals(googleEvent.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
                {
                    localEvent.IsDeleted = true;
                    if (await _repository.TryUpsertSyncedEventAsync(localEvent, localEvent))
                    {
                        restored++;
                    }
                    else
                    {
                        failed++;
                        failures.Add(CreateFailureDiagnostic(localEvent, "ローカル変更破棄", new InvalidOperationException("破棄処理中にローカル予定が変更されました。"), "新しいローカル変更を保持しました。"));
                    }
                    continue;
                }

                var restoredEvent = GoogleEventMapper.FromGoogleEvent(
                    googleEvent,
                    localEvent.CalendarId,
                    GetDefaultReminders(reminderDefaults, localEvent.CalendarId),
                    settings.AdoptGoogleEmailRemindersAsLocalNotifications);
                if (await _repository.TryUpsertSyncedEventAsync(restoredEvent, localEvent))
                {
                    restored++;
                }
                else
                {
                    failed++;
                    failures.Add(CreateFailureDiagnostic(localEvent, "ローカル変更破棄", new InvalidOperationException("破棄処理中にローカル予定が変更されました。"), "新しいローカル変更を保持しました。"));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                failures.Add(CreateFailureDiagnostic(localEvent, "ローカル変更破棄", ex, "Googleから再取得できないため変更しませんでした。"));
            }
        }

        var result = new SyncResult(
            0,
            restored,
            0,
            0,
            failed,
            deleted,
            0,
            startedAt,
            DateTimeOffset.Now,
            $"ローカル変更破棄: 復元 {restored} / ローカル新規削除 {deleted} / 失敗 {failed}");
        await SaveFailureDiagnosticsAsync(failures, localIds);
        await SaveSyncResultAsync(result, settings.EnableSyncDiagnostics);
        return result;
    }

    public async Task<int> PullAsync(AppSettings settings, IEnumerable<string>? calendarIds = null, CancellationToken cancellationToken = default)
    {
        EnsureOAuthSettings(settings);

        var client = await CreateBoundClientAsync(settings, cancellationToken);
        var reminderDefaults = await LoadCalendarReminderDefaultsAsync(client, cancellationToken);
        var targets = calendarIds?
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (targets is null || targets.Length == 0)
        {
            targets = ResolveConfiguredTargetCalendarIds(settings).ToArray();
        }

        var pulled = 0;
        var allFailures = new List<SyncFailureDiagnostic>();
        foreach (var calendarId in targets)
        {
            var failures = new List<SyncFailureDiagnostic>();
            if (!await EnsureCalendarIdentityUniqueAsync(calendarId, settings.GoogleCalendarSyncBinding!.PrimaryCalendarId, failures))
            {
                allFailures.AddRange(failures);
                continue;
            }

            if (!await RecoverUncertainCreatesBeforePullAsync(client, calendarId,
                    settings.GoogleCalendarSyncBinding.BindingId, settings.GoogleCalendarSyncBinding.PrimaryCalendarId,
                    await _repository.LoadDirtyEventsAsync(), failures, cancellationToken))
            {
                allFailures.AddRange(failures);
                continue;
            }

            var unresolvedCreates = await GetUnlinkedDirtyNormalEventsAsync(await _repository.LoadDirtyEventsAsync(), calendarId);
            if (unresolvedCreates.Length > 0)
            {
                failures.AddRange(CreateAmbiguousCreateDiagnostics(calendarId, unresolvedCreates));
                allFailures.AddRange(failures);
                continue;
            }

            var pull = await PullRemoteEventsAsync(client, calendarId, settings.GoogleCalendarSyncBinding.BindingId,
                settings.SyncConflictPolicy, failures, reminderDefaults, settings.AdoptGoogleEmailRemindersAsLocalNotifications, cancellationToken);
            pulled += pull.Pulled;
            allFailures.AddRange(failures);
        }

        await SavePullFailureDiagnosticsAsync(allFailures, targets);
        return pulled;
    }

    public async Task<int> RefreshReminderMetadataAsync(
        AppSettings settings,
        DateTimeOffset timeMin,
        DateTimeOffset timeMax,
        CancellationToken cancellationToken = default)
    {
        var result = await RefreshRemoteEventsAndReminderMetadataAsync(settings, timeMin, timeMax, cancellationToken);
        return result.TotalAffected;
    }

    public async Task<GoogleReminderRefreshResult> RefreshRemoteEventsAndReminderMetadataAsync(
        AppSettings settings,
        DateTimeOffset timeMin,
        DateTimeOffset timeMax,
        CancellationToken cancellationToken = default)
    {
        EnsureOAuthSettings(settings);

        var client = await CreateBoundClientAsync(settings, cancellationToken);
        var reminderDefaults = await LoadCalendarReminderDefaultsAsync(client, cancellationToken);
        return await RefreshRemoteEventsAndReminderMetadataCoreAsync(
            client,
            reminderDefaults,
            settings,
            timeMin,
            timeMax,
            cancellationToken);
    }

    private async Task<GoogleReminderRefreshResult> RefreshRemoteEventsAndReminderMetadataCoreAsync(
        IGoogleCalendarClient client,
        IReadOnlyDictionary<string, IReadOnlyList<GoogleReminderOverride>> reminderDefaults,
        AppSettings settings,
        DateTimeOffset timeMin,
        DateTimeOffset timeMax,
        CancellationToken cancellationToken)
    {
        var updated = 0;
        var upserted = 0;
        var skipped = 0;
        var dirtyEvents = await _repository.LoadDirtyEventsAsync();

        foreach (var calendarId in await ResolveTargetCalendarIdsAsync(settings))
        {
            var duplicateFailures = new List<SyncFailureDiagnostic>();
            if (!await EnsureCalendarIdentityUniqueAsync(calendarId, settings.GoogleCalendarSyncBinding!.PrimaryCalendarId, duplicateFailures))
            {
                skipped++;
                continue;
            }

            var recoveryFailures = new List<SyncFailureDiagnostic>();
            if (!await RecoverUncertainCreatesBeforePullAsync(client, calendarId,
                    settings.GoogleCalendarSyncBinding.BindingId, settings.GoogleCalendarSyncBinding.PrimaryCalendarId,
                    dirtyEvents, recoveryFailures, cancellationToken))
            {
                skipped++;
                continue;
            }

            var unresolvedCreates = await GetUnlinkedDirtyNormalEventsAsync(dirtyEvents, calendarId);
            if (unresolvedCreates.Length > 0)
            {
                skipped += unresolvedCreates.Length;
                continue;
            }

            string? pageToken = null;
            do
            {
                var page = await client.ListEventsAsync(
                    new GoogleEventListRequest(
                        calendarId,
                        SyncToken: null,
                        pageToken,
                        timeMin,
                        ShowDeleted: false,
                        SingleEvents: false,
                        MaxResults: 2500,
                        TimeMax: timeMax),
                    cancellationToken);
                foreach (var googleEvent in page.Items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(googleEvent.Id)
                        || string.Equals(googleEvent.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
                    {
                        skipped++;
                        continue;
                    }

                    var mapped = GoogleEventMapper.FromGoogleEvent(
                        googleEvent,
                        calendarId,
                        GetDefaultReminders(reminderDefaults, calendarId),
                        settings.AdoptGoogleEmailRemindersAsLocalNotifications);
                    var local = await _repository.FindEventByGoogleEventIdAsync(calendarId, googleEvent.Id);
                    if (local is null)
                    {
                        await _repository.UpsertSyncedEventAsync(mapped);
                        upserted++;
                    }
                    else if (await _repository.UpdateGoogleReminderMetadataAsync(
                        calendarId,
                        googleEvent.Id,
                        mapped.ReminderMinutesBeforeStart,
                        mapped.EffectiveAppReminderMinutesBeforeStart,
                        mapped.EffectiveGoogleEmailReminderMinutesBeforeStart,
                        mapped.GoogleReminderMetadata))
                    {
                        updated++;
                    }
                    else
                    {
                        skipped++;
                    }
                }

                pageToken = page.NextPageToken;
            }
            while (!string.IsNullOrWhiteSpace(pageToken));
        }

        var result = new GoogleReminderRefreshResult(updated, upserted, skipped);
        Debug.WriteLine($"RefreshReminderMetadata updated={updated} upserted={upserted} skipped={skipped}.");
        return result;
    }

    public async Task<SyncPreview> PreviewAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        EnsureOAuthSettings(settings);

        var client = await CreateBoundClientAsync(settings, cancellationToken);
        var reminderDefaults = await LoadCalendarReminderDefaultsAsync(client, cancellationToken);
        var pushItems = new List<SyncPreviewItem>();
        var pullItems = new List<SyncPreviewItem>();
        var deleteItems = new List<SyncPreviewItem>();
        var conflictItems = new List<SyncPreviewItem>();
        var untrustedConflictApprovals = new List<SyncConflictApprovalItem>();
        var errorItems = new List<SyncPreviewItem>();
        var calendars = new List<SyncCalendarDiagnostic>();
        var dirtyEvents = await _repository.LoadDirtyEventsAsync();
        var duplicateCheckFailures = new List<SyncFailureDiagnostic>();

        foreach (var calendarId in ResolveTargetCalendarIds(settings, dirtyEvents))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var calendarDirty = dirtyEvents.Where(e => e.CalendarId == calendarId).OrderBy(e => e.UpdatedAt).ToArray();
            var syncToken = await _repository.GetSyncTokenAsync(calendarId);
            calendars.Add(new SyncCalendarDiagnostic(calendarId, !string.IsNullOrWhiteSpace(syncToken), calendarDirty.Length));

            if (!await EnsureCalendarIdentityUniqueAsync(calendarId, settings.GoogleCalendarSyncBinding!.PrimaryCalendarId, duplicateCheckFailures))
            {
                errorItems.Add(new SyncPreviewItem(calendarId, null, null, "重複Google IDの確認待ち", null, "held",
                    "同じカレンダーに同一Google予定IDを持つローカル行が複数あります。同期・自動削除は行わず、データを保持しました。"));
                continue;
            }

            var isPrimary = string.Equals(calendarId, GoogleCalendarDefaults.PrimaryCalendarId, StringComparison.Ordinal)
                || string.Equals(calendarId, settings.GoogleCalendarSyncBinding.PrimaryCalendarId, StringComparison.Ordinal);
            var targetIdentities = isPrimary
                ? new[] { GoogleCalendarDefaults.PrimaryCalendarId, settings.GoogleCalendarSyncBinding.PrimaryCalendarId }.ToHashSet(StringComparer.Ordinal)
                : new[] { calendarId }.ToHashSet(StringComparer.Ordinal);
            var uncertainOperations = (await _repository.LoadSyncCreateOperationsAsync())
                .Where(operation => ((operation.CalendarId is not null && targetIdentities.Contains(operation.CalendarId))
                        || (operation.CalendarId is null && targetIdentities.Contains(operation.LocalCalendarId ?? string.Empty)))
                    && (operation.State is SyncCreateOperationState.InFlight or SyncCreateOperationState.OutcomeUnknown
                        or SyncCreateOperationState.Held or SyncCreateOperationState.Orphaned)
                    && !string.Equals(operation.ReasonCode, "CancelledBeforeRequest", StringComparison.Ordinal))
                .ToArray();
            if (uncertainOperations.Length > 0)
            {
                errorItems.Add(new SyncPreviewItem(calendarId, null, null, "新規登録結果の確認待ち", null, "held",
                    $"同じ安定ID・markerでGoogle側の登録結果を確認する操作が {uncertainOperations.Length} 件あります。Previewでは状態を変更せず、このカレンダーの同期案を保留しました。"));
                continue;
            }

            var unresolvedCreates = await GetUnlinkedDirtyNormalEventsAsync(calendarDirty);
            if (unresolvedCreates.Length > 0)
            {
                errorItems.Add(new SyncPreviewItem(
                    calendarId,
                    null,
                    null,
                    "新規登録の確認待ち",
                    null,
                    "held",
                    $"Google Event IDのない未同期予定が {unresolvedCreates.Length} 件あります。新規か、以前にGoogleへ登録済みか判定できないため、このカレンダーの取得・送信・同期token更新を保留しました。予定内容を保持したまま、同期センターで登録状況を確認してください。"));
                continue;
            }

            RemoteDelta remoteDelta;
            IReadOnlyList<SyncPlanItem> previewPlan;
            ResolvedSyncPlan resolved;
            var previewFailures = new List<SyncFailureDiagnostic>();
            try
            {
                resolved = await ResolveSyncPlanAsync(client, calendarId, calendarDirty, syncToken,
                    settings.SyncConflictPolicy, isPreview: true, previewFailures, cancellationToken);
                if (!resolved.Delta.Success)
                {
                    errorItems.Add(CreateCalendarPreviewFailure(calendarId, previewFailures));
                    continue;
                }
                remoteDelta = resolved.Delta with { Events = resolved.EffectiveRemoteEvents };
                previewPlan = resolved.Plan;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var guidance = GoogleSyncFailureClassifier.Classify(ex, "RemoteList");
                errorItems.Add(new SyncPreviewItem(calendarId, null, null, "Preview error", null, "error",
                    $"分類: {guidance.Category} / {guidance.Message}"));
                continue;
            }

            foreach (var failedLocalId in resolved.FailedLocalIds)
            {
                var localEvent = calendarDirty.FirstOrDefault(item => item.Id == failedLocalId)
                    ?? await _repository.FindEventByIdAsync(failedLocalId);
                if (localEvent is null) continue;
                var failure = previewFailures.LastOrDefault(item =>
                    item.LocalId == failedLocalId
                    || !string.IsNullOrWhiteSpace(localEvent.GoogleEventId) && item.GoogleEventId == localEvent.GoogleEventId);
                errorItems.Add(CreateDirtyLookupPreviewFailure(calendarId, localEvent, failure));
            }

            foreach (var localEvent in previewPlan
                         .Where(item => item.Action == SyncPlanAction.PushLocal && item.LocalEvent is not null)
                         .Select(item => item.LocalEvent!)
                         .DistinctBy(item => item.Id))
            {
                var planItem = previewPlan.FirstOrDefault(item => string.Equals(item.LocalEvent?.Id, localEvent.Id, StringComparison.Ordinal));
                if (planItem?.Action != SyncPlanAction.PushLocal)
                {
                    continue;
                }

                var textMergePreview = TextMergeExecutionResult.NotApplicable;
                if (planItem.IsConflict && planItem.RemoteEvent is { } conflictRemote)
                {
                    textMergePreview = await TryMergeTextConflictAsync(
                        client, calendarId, settings.GoogleCalendarSyncBinding.BindingId,
                        localEvent, conflictRemote, settings.SyncConflictPolicy, cancellationToken, isPreview: true);
                    if (textMergePreview == TextMergeExecutionResult.SkippedConflict)
                    {
                        conflictItems.Add(ToPreviewItem(calendarId, localEvent, "conflict",
                            $"信頼済みsnapshot上で同一テキスト項目が競合しています。設定: {settings.SyncConflictPolicy}"));
                        continue;
                    }
                    if (textMergePreview == TextMergeExecutionResult.SkippedLocalChanged)
                    {
                        conflictItems.Add(ToPreviewItem(calendarId, localEvent, "conflict",
                            "Preview中にローカル予定または同期基準が更新されました。最新状態を再読込して再試行します。"));
                        continue;
                    }
                    if (textMergePreview == TextMergeExecutionResult.SkippedUnsupportedFields)
                    {
                        conflictItems.Add(ToPreviewItem(calendarId, localEvent, "conflict",
                            "日時・繰り返し・ToDo・通知などの変更が同時に検出されました。予定単位の自動上書きを停止し、両方の値を確認してください。"));
                        continue;
                    }
                    if (textMergePreview == TextMergeExecutionResult.SkippedUntrustedBaseline)
                    {
                        untrustedConflictApprovals.Add(CreateConflictApprovalItem(calendarId, localEvent, conflictRemote));
                        conflictItems.Add(ToPreviewItem(calendarId, localEvent, "conflict",
                            $"信頼できる同期基準snapshotまたはremote identity/ETagを確認できないため、自動上書きを保留します。競合方針: {settings.SyncConflictPolicy}。両方の値を確認してください。")
                            with { FieldDiffs = BuildFieldDiffs(localEvent, GoogleEventMapper.FromGoogleEvent(conflictRemote, calendarId), "UntrustedBaselineConflict") });
                        continue;
                    }
                }

                var wasNotFound = resolved.NotFoundLocalIds.Contains(localEvent.Id);
                var detail = wasNotFound
                    ? localEvent.IsDeleted
                        ? "Google側では既に削除済み"
                        : localEvent.IsRecurrenceException
                            ? "Google側の繰り返し予定を確認できないため、再作成せず未同期のまま保持予定"
                            : "Google側に存在しないため再作成予定"
                    : planItem.RequiresTodoReminderCleanup
                        ? "Googleへ送信予定。同じ更新でGoogle側の通知も削除します。アプリ内通知は期限日の08:15です。"
                        : textMergePreview == TextMergeExecutionResult.Applied
                            ? $"信頼済みsnapshotを基準に件名・場所・説明の3-way mergeを条件付き更新予定（競合方針: {settings.SyncConflictPolicy}）。"
                        : localEvent.IsDeleted ? "Googleから削除予定" : "Googleへ送信予定";
                var item = ToPreviewItem(calendarId, localEvent, localEvent.IsDeleted ? "delete" : "push", detail);
                if (planItem.RequiresTodoReminderCleanup)
                {
                    item = item with { ChangeFields = EventDirtyFieldTracker.MergeFieldNames(item.ChangeFields, "Reminder") };
                }
                var remoteForDiff = planItem.RemoteEvent is { } plannedRemoteEvent
                    ? GoogleEventMapper.FromGoogleEvent(
                        plannedRemoteEvent,
                        calendarId,
                        GetDefaultReminders(reminderDefaults, calendarId),
                        settings.AdoptGoogleEmailRemindersAsLocalNotifications)
                    : wasNotFound ? null : await TryLoadRemoteForPreviewAsync(
                        client,
                        calendarId,
                        localEvent,
                        reminderDefaults,
                        settings.AdoptGoogleEmailRemindersAsLocalNotifications,
                        cancellationToken);
                item = item with { FieldDiffs = remoteForDiff is null ? [] : BuildFieldDiffs(localEvent, remoteForDiff, "LocalToGoogle") };

                if (localEvent.IsDeleted)
                {
                    deleteItems.Add(item);
                }
                else
                {
                    pushItems.Add(item);
                }
            }

            try
            {
                foreach (var googleEvent in remoteDelta.Events)
                {
                    var remoteEvent = GoogleEventMapper.FromGoogleEvent(
                        googleEvent,
                        calendarId,
                        GetDefaultReminders(reminderDefaults, calendarId),
                        settings.AdoptGoogleEmailRemindersAsLocalNotifications);
                    var item = ToPreviewItem(calendarId, remoteEvent, "pull", "Googleから取得予定");
                    var local = await _repository.FindEventByGoogleEventIdAsync(calendarId, googleEvent.Id);
                    var planItem = previewPlan.FirstOrDefault(entry => string.Equals(entry.RemoteEvent?.Id, googleEvent.Id, StringComparison.Ordinal));
                    if (planItem is { IsConflict: true, LocalEvent: not null } plannedConflict
                        && planItem.Action != SyncPlanAction.PushLocal)
                    {
                        local = plannedConflict.LocalEvent;
                        var textMergePreview = await TryMergeTextConflictAsync(
                            client, calendarId, settings.GoogleCalendarSyncBinding.BindingId,
                            local, googleEvent, settings.SyncConflictPolicy, cancellationToken, isPreview: true);
                        if (textMergePreview == TextMergeExecutionResult.Applied)
                        {
                            var mergeItem = ToPreviewItem(calendarId, local, "push",
                                "信頼済みsnapshotを基準に件名・場所・説明の3-way mergeを条件付き更新予定。")
                                with { FieldDiffs = BuildFieldDiffs(local, remoteEvent, "ThreeWayMerge") };
                            pushItems.Add(mergeItem);
                            continue;
                        }
                        if (textMergePreview == TextMergeExecutionResult.SkippedLocalChanged)
                        {
                            conflictItems.Add(ToPreviewItem(calendarId, local, "conflict",
                                "Preview中にローカル予定または同期基準が更新されました。最新状態を再読込して再試行します。"));
                            continue;
                        }
                        if (textMergePreview == TextMergeExecutionResult.SkippedUnsupportedFields)
                        {
                            conflictItems.Add(ToPreviewItem(calendarId, local, "conflict",
                                "日時・繰り返し・ToDo・通知などの変更が同時に検出されました。予定単位の自動上書きを停止し、両方の値を確認してください。"));
                            continue;
                        }
                        if (textMergePreview == TextMergeExecutionResult.SkippedUntrustedBaseline)
                        {
                            untrustedConflictApprovals.Add(CreateConflictApprovalItem(calendarId, local, googleEvent));
                            conflictItems.Add(ToPreviewItem(calendarId, local, "conflict",
                                $"信頼できる同期基準snapshotまたはremote identity/ETagを確認できないため、自動上書きを保留します。競合方針: {settings.SyncConflictPolicy}。両方の値を確認してください。")
                                with { FieldDiffs = BuildFieldDiffs(local, remoteEvent, "UntrustedBaselineConflict") });
                            continue;
                        }
                        if (planItem.Action == SyncPlanAction.SkipConflict)
                        {
                            conflictItems.Add(item with { Detail = $"ローカル未同期変更とGoogle変更が競合: {settings.SyncConflictPolicy}" });
                            var conflictIndex = conflictItems.Count - 1;
                            conflictItems[conflictIndex] = conflictItems[conflictIndex] with
                            {
                                LocalId = local.Id,
                                ChangeFields = planItem.RequiresTodoReminderCleanup
                                    ? EventDirtyFieldTracker.MergeFieldNames(local.DirtyFields, "Reminder")
                                    : local.DirtyFields,
                                Detail = planItem.RequiresTodoReminderCleanup
                                    ? "通常フィールドは競合のためスキップします。Google側の通知だけ削除予定です。ローカルの未同期変更は維持されます。"
                                    : $"Conflict: {settings.SyncConflictPolicy}",
                                FieldDiffs = BuildFieldDiffs(local, remoteEvent, "Conflict")
                            };
                        }
                        else if (planItem.Action == SyncPlanAction.PullRemote)
                        {
                            if (remoteEvent.IsDeleted)
                            {
                                deleteItems.Add(item with { Kind = "remote-delete", Detail = "Google側削除を反映予定" });
                            }
                            else
                            {
                                pullItems.Add(item);
                            }
                        }
                    }
                    else if (planItem?.Action == SyncPlanAction.PullRemote && remoteEvent.IsDeleted)
                    {
                        deleteItems.Add(item with { Kind = "remote-delete", Detail = "Google側削除を反映予定" });
                    }
                    else if (planItem?.Action == SyncPlanAction.PullRemote)
                    {
                        pullItems.Add(planItem.RequiresTodoReminderCleanup
                            ? item with
                            {
                                LocalId = planItem.LocalEvent?.Id,
                                ChangeFields = "Reminder",
                                Detail = planItem.LocalEvent?.IsDirty == true
                                    ? "Google側の通知を削除してから取得予定。アプリ内通知は期限日の08:15です。"
                                    : "Google側の通知を削除予定。アプリ内通知は期限日の08:15です。"
                            }
                            : item);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errorItems.Add(new SyncPreviewItem(calendarId, null, null, "Preview error", null, "error", GoogleSyncFailureClassifier.Classify(ex, "Preview").Message));
            }
        }

        return new SyncPreview(DateTimeOffset.Now, pushItems, pullItems, deleteItems, conflictItems, errorItems, calendars)
        {
            ConflictPolicy = settings.SyncConflictPolicy,
            AccountBindingId = settings.GoogleCalendarSyncBinding?.BindingId,
            UntrustedConflictApprovals = untrustedConflictApprovals
        };
    }

    public async Task<SyncDiagnosticsSnapshot> LoadDiagnosticsAsync(AppSettings settings)
    {
        var history = await LoadSyncHistoryAsync();
        var failures = await LoadFailureDiagnosticsAsync();
        var dirtyEvents = await _repository.LoadDirtyEventsAsync();
        var createOperations = (await _repository.LoadSyncCreateOperationsAsync())
            .Where(item => item.State != SyncCreateOperationState.Confirmed)
            .ToArray();
        var localEventsById = new Dictionary<string, CalendarEvent?>(StringComparer.Ordinal);
        foreach (var localId in createOperations.Select(operation => operation.LocalEventId).Distinct(StringComparer.Ordinal))
        {
            localEventsById[localId] = await _repository.FindEventByIdAsync(localId);
        }
        var createOperationsByLocalId = createOperations
            .GroupBy(operation => operation.LocalEventId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(item => item.UpdatedAtUtcTicks).First(), StringComparer.Ordinal);
        var operationCountsByLocalId = createOperations
            .GroupBy(operation => operation.LocalEventId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var binding = settings.GoogleCalendarSyncBinding;
        var diagnosticCalendarIds = ResolveTargetCalendarIds(settings, dirtyEvents)
            .Concat(createOperations.SelectMany(operation => new[] { operation.CalendarId, operation.LocalCalendarId }))
            .OfType<string>()
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        if (binding is not null)
        {
            diagnosticCalendarIds.Add(binding.PrimaryCalendarId);
            diagnosticCalendarIds.Add(GoogleCalendarDefaults.PrimaryCalendarId);
        }
        var mappingRows = await _repository.LoadGoogleEventMappingsAsync(diagnosticCalendarIds.ToArray());
        string CanonicalCalendarId(string calendarId) =>
            string.Equals(calendarId, GoogleCalendarDefaults.PrimaryCalendarId, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(binding?.PrimaryCalendarId)
                    ? binding.PrimaryCalendarId
                    : calendarId;
        var eventMappingsByRemote = mappingRows
            .GroupBy(item => (CalendarId: CanonicalCalendarId(item.CalendarId), item.GoogleEventId))
            .ToDictionary(group => group.Key, group => group.ToArray());
        var operationsByRemote = createOperations
            .Where(item => !string.IsNullOrWhiteSpace(item.RemoteEventId)
                && !string.IsNullOrWhiteSpace(item.CalendarId))
            .GroupBy(item => (CalendarId: CanonicalCalendarId(item.CalendarId!), RemoteId: item.RemoteEventId!))
            .ToDictionary(group => group.Key, group => group.ToArray());
        var duplicateEventKeys = eventMappingsByRemote
            .Where(pair => pair.Value.Select(item => item.LocalEventId).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(pair => pair.Key)
            .ToHashSet();
        var duplicateOperationKeys = operationsByRemote
            .Where(pair => pair.Value.Length > 1)
            .Select(pair => pair.Key)
            .ToHashSet();
        var dirtyIds = dirtyEvents.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var activeFailures = failures
            .Where(failure => string.IsNullOrWhiteSpace(failure.LocalId) || dirtyIds.Contains(failure.LocalId))
            .ToArray();
        var calendars = new List<SyncCalendarDiagnostic>();
        foreach (var calendarId in ResolveTargetCalendarIds(settings, dirtyEvents))
        {
            var syncToken = await _repository.GetSyncTokenAsync(calendarId);
            calendars.Add(new SyncCalendarDiagnostic(
                calendarId,
                !string.IsNullOrWhiteSpace(syncToken),
                dirtyEvents.Count(item => item.CalendarId == calendarId)));
        }

        var dirtyItems = dirtyEvents
            .OrderBy(item => item.UpdatedAt)
            .Select(item => ToDirtyItem(item,
                activeFailures.LastOrDefault(failure => string.Equals(failure.LocalId, item.Id, StringComparison.Ordinal)),
                createOperationsByLocalId.GetValueOrDefault(item.Id)))
            .ToArray();

        var operationDiagnostics = new List<SyncCreateOperationDiagnostic>();
        foreach (var operation in createOperations)
        {
            var local = localEventsById[operation.LocalEventId];
            var count = operationCountsByLocalId[operation.LocalEventId];
            var canonicalCalendar = CanonicalCalendarId(operation.CalendarId ?? operation.LocalCalendarId ?? string.Empty);
            var remoteId = operation.RemoteEventId ?? operation.OperationId;
            var remoteKey = (CalendarId: canonicalCalendar, RemoteId: remoteId);
            var hasDuplicateRemoteMapping = duplicateEventKeys.Contains(remoteKey)
                || duplicateOperationKeys.Contains(remoteKey)
                || (eventMappingsByRemote.TryGetValue(remoteKey, out var existingMappings)
                    && existingMappings.Any(mapping => local is null || !string.Equals(mapping.LocalEventId, local.Id, StringComparison.Ordinal)));
            var blockReason = GetCreateReconciliationBlockReason(operation, local, count, settings, canonicalCalendar, hasDuplicateRemoteMapping);
            var isUnresolved = operation.State != SyncCreateOperationState.Confirmed
                || local is null
                || count > 1
                || hasDuplicateRemoteMapping;
            if (!isUnresolved) continue;
            operationDiagnostics.Add(new SyncCreateOperationDiagnostic(
                operation.OperationId,
                operation.LocalEventId,
                operation.State.ToString(),
                operation.ReasonCode,
                operation.Diagnostic,
                operation.LocalCalendarId ?? local?.CalendarId ?? "(不明)",
                operation.CalendarId,
                operation.RemoteEventId ?? operation.OperationId,
                operation.AccountBindingId,
                new DateTimeOffset(Math.Clamp(operation.UpdatedAtUtcTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), TimeSpan.Zero),
                count,
                local is not null,
                local?.IsDirty ?? false,
                local?.IsDeleted ?? false,
                local?.GoogleEventId,
                string.IsNullOrEmpty(blockReason),
                blockReason));
        }

        var duplicateDiagnostics = new List<SyncDuplicateMappingDiagnostic>();
        foreach (var key in duplicateEventKeys.Union(duplicateOperationKeys))
        {
            var eventRows = eventMappingsByRemote.GetValueOrDefault(key) ?? [];
            var operations = operationsByRemote.GetValueOrDefault(key) ?? [];
            duplicateDiagnostics.Add(new SyncDuplicateMappingDiagnostic(
                key.CalendarId,
                key.Item2,
                eventRows.Select(item => item.LocalEventId).Concat(operations.Select(item => item.LocalEventId))
                    .Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToArray(),
                operations.Select(item => item.OperationId).Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToArray(),
                duplicateEventKeys.Contains(key),
                duplicateOperationKeys.Contains(key)));
        }

        return new SyncDiagnosticsSnapshot(history.FirstOrDefault(), history, calendars, dirtyEvents.Count, dirtyItems, activeFailures)
        {
            CreateOperations = operationDiagnostics.OrderBy(item => item.UpdatedAt).ThenBy(item => item.LocalEventId, StringComparer.Ordinal).ToArray(),
            DuplicateMappings = duplicateDiagnostics.OrderBy(item => item.CalendarId, StringComparer.Ordinal).ThenBy(item => item.RemoteEventId, StringComparer.Ordinal).ToArray()
        };
    }

    private static string GetCreateReconciliationBlockReason(
        SyncCreateOperation operation,
        CalendarEvent? local,
        int operationCount,
        AppSettings settings,
        string canonicalCalendarId,
        bool duplicateRemoteMapping)
    {
        if (operationCount != 1)
            return $"同じローカル予定を参照する作成操作が複数あります ({operationCount} 件)。統合せず保留してください。";
        if (local is null)
            return "ローカル予定が見つかりません。孤立操作として保留し、別予定へ割り当てないでください。";
        if (local.IsDeleted)
            return "ローカル予定は削除済みです。Google側の予定を自動変更せず保留してください。";
        if (operation.State is not (SyncCreateOperationState.OutcomeUnknown or SyncCreateOperationState.Held))
            return $"状態 {operation.State} は明示再照合の対象外です。通常の同期処理を確認してください。";
        if (!string.Equals(local.CalendarId, operation.LocalCalendarId, StringComparison.Ordinal))
            return "ローカルカレンダーがintent作成時の値と異なるため保留してください。";
        if (settings.GoogleCalendarSyncBinding is not { } binding)
            return "Googleアカウントbindingが設定されていないため、再照合できません。";
        if (!string.Equals(operation.AccountBindingId, binding.BindingId, StringComparison.Ordinal))
            return "Googleアカウントbindingが一致しないため、現在のアカウントへ結び付けないでください。";
        var expectedCalendar = string.Equals(local.CalendarId, GoogleCalendarDefaults.PrimaryCalendarId, StringComparison.Ordinal)
            ? binding.PrimaryCalendarId
            : local.CalendarId;
        if (!string.Equals(operation.CalendarId, expectedCalendar, StringComparison.Ordinal)
            || !string.Equals(operation.RemoteEventId, operation.OperationId, StringComparison.Ordinal)
            || !string.Equals(canonicalCalendarId, expectedCalendar, StringComparison.Ordinal))
            return "canonical calendarまたは安定IDが現在のintentと一致しないため保留してください。";
        if (!string.IsNullOrWhiteSpace(local.GoogleEventId)
            && !string.Equals(local.GoogleEventId, operation.OperationId, StringComparison.Ordinal))
            return "ローカル行に別のGoogle IDが割り当てられているため保留してください。";
        if (duplicateRemoteMapping)
            return "安定IDに複数のローカル行または作成操作が関連付いています。自動統合せず保留してください。";
        return string.Empty;
    }

    public async Task<CreateReconciliationPreview> PreviewCreateReconciliationAsync(
        AppSettings settings,
        string localEventId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localEventId);
        try
        {
            var candidate = await LoadCreateReconciliationCandidateAsync(settings, localEventId, cancellationToken);
            return ToCreateReconciliationPreview(candidate, canConfirm: true,
                "Google上の安定ID・marker・作成時フィールドを読み取り確認しました。まだローカル状態は変更していません。");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            var operations = await _repository.LoadSyncCreateOperationsAsync(localEventId);
            var operation = operations.Count == 1 ? operations[0] : null;
            var localEvent = await _repository.FindEventByIdAsync(localEventId);
            return new CreateReconciliationPreview(
                localEventId, operation?.OperationId ?? "", operation?.State.ToString() ?? "Missing",
                operation?.UpdatedAtUtcTicks ?? 0, localEvent?.UpdatedAt.UtcTicks ?? 0,
                operation?.AccountBindingId ?? "", operation?.CalendarId ?? "",
                operation?.RemoteEventId ?? operation?.OperationId ?? "", operation?.Marker ?? "", "",
                localEvent?.Title ?? "(予定なし)", "(未確認)", localEvent?.Start.ToString("O") ?? "", "",
                false, operations.Count > 1
                    ? $"安全に再照合できません。対象の作成操作が複数あるため、データは変更していません。操作数: {operations.Count}"
                    : $"安全に再照合できません。データは変更していません。理由: {GetSafeCreateReconciliationFailure(exception)}");
        }
    }

    public async Task<bool> ConfirmCreateReconciliationAsync(
        AppSettings settings,
        CreateReconciliationPreview approvedPreview,
        bool userApproved,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approvedPreview);
        if (!userApproved || !approvedPreview.CanConfirm) return false;

        var current = await LoadCreateReconciliationCandidateAsync(settings, approvedPreview.LocalEventId, cancellationToken);
        var currentPreview = ToCreateReconciliationPreview(current, canConfirm: true, "再確認済み");
        if (!SameCreateReconciliationPreview(approvedPreview, currentPreview))
        {
            throw new InvalidOperationException("確認画面を表示した後に予定・操作・Google側の状態が変わりました。最新の内容を再確認してください。");
        }

        var completed = current.Operation with
        {
            State = SyncCreateOperationState.Confirmed,
            Diagnostic = null,
            ReasonCode = null
        };
        var saved = await _repository.CompleteSyncCreateOperationAsync(
            completed,
            current.Operation.UpdatedAtUtcTicks,
            current.Remote.ETag!,
            JsonSerializer.Serialize(current.Remote),
            approvedPreview.CurrentLocalRevisionUtcTicks);
        if (!saved)
        {
            throw new InvalidOperationException("承認後にローカルrevisionまたは同期操作が変わったため確定しませんでした。再照合をやり直してください。");
        }

        return true;
    }

    private async Task<CreateReconciliationCandidate> LoadCreateReconciliationCandidateAsync(
        AppSettings settings,
        string localEventId,
        CancellationToken cancellationToken)
    {
        var operations = await _repository.LoadSyncCreateOperationsAsync(localEventId);
        if (operations.Count != 1) throw new InvalidOperationException("対象の安定ID作成操作が一意にありません。");
        var operation = operations[0];
        if (operation.State is not (SyncCreateOperationState.OutcomeUnknown or SyncCreateOperationState.Held))
            throw new InvalidOperationException($"状態 {operation.State} は安定ID再照合の対象外です。状態を自動解除しません。");
        var binding = settings.GoogleCalendarSyncBinding
            ?? throw new InvalidOperationException("Googleアカウントbindingが未確定です。復元データを現在のアカウントへ結び付けません。");
        if (!string.Equals(operation.AccountBindingId, binding.BindingId, StringComparison.Ordinal))
            throw new InvalidOperationException("作成操作と現在のGoogleアカウントbindingが一致しません。");
        var client = await CreateBoundClientAsync(settings, cancellationToken);
        var localEvent = await _repository.FindEventByIdAsync(localEventId)
            ?? throw new InvalidOperationException("未同期のローカル予定が見つからないため、孤児操作として保留します。");
        if (localEvent.IsDeleted || !string.Equals(localEvent.CalendarId, operation.LocalCalendarId, StringComparison.Ordinal))
            throw new InvalidOperationException("予定の削除状態またはローカルカレンダーが操作時の値と異なります。");
        var expectedCalendar = string.Equals(localEvent.CalendarId, GoogleCalendarDefaults.PrimaryCalendarId, StringComparison.Ordinal)
            ? binding.PrimaryCalendarId
            : localEvent.CalendarId;
        if (!string.Equals(operation.CalendarId, expectedCalendar, StringComparison.Ordinal)
            || !string.Equals(operation.RemoteEventId, operation.OperationId, StringComparison.Ordinal))
            throw new InvalidOperationException("canonical calendarまたは安定IDが作成操作と一致しません。");

        if (!string.IsNullOrWhiteSpace(localEvent.GoogleEventId)
            && !string.Equals(localEvent.GoogleEventId, operation.OperationId, StringComparison.Ordinal))
            throw new InvalidOperationException("ローカル予定に別のGoogle event IDが割り当てられています。");
        IEnumerable<string> mappingCalendars = string.Equals(operation.CalendarId, binding.PrimaryCalendarId, StringComparison.Ordinal)
            ? new[] { operation.CalendarId!, GoogleCalendarDefaults.PrimaryCalendarId }.Distinct(StringComparer.Ordinal)
            : [operation.CalendarId!];
        foreach (var mappingCalendar in mappingCalendars)
        {
            var existingMapping = await _repository.FindEventByGoogleEventIdAsync(mappingCalendar, operation.OperationId);
            if (existingMapping is not null && !string.Equals(existingMapping.Id, localEvent.Id, StringComparison.Ordinal))
                throw new InvalidOperationException("安定IDが別のローカル予定に割り当てられているため、再照合を保留します。");
        }

        var remote = await client.GetEventAsync(operation.CalendarId!, operation.OperationId, cancellationToken);
        ValidateCreateResponse(remote, operation);
        if (string.IsNullOrWhiteSpace(remote.ETag)) throw new InvalidOperationException("Google予定にETagがなく、条件付き確定できません。");
        var payload = JsonSerializer.Deserialize<Event>(operation.PayloadJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("保存済み作成payloadを読み取れません。");
        if (!CreateAppFieldsMatch(payload, remote))
            throw new InvalidOperationException("安定IDとmarkerは一致しましたが、Google側の作成フィールドが送信payloadと異なるため確定を保留します。");
        return new CreateReconciliationCandidate(operation, localEvent, remote);
    }

    private static string GetSafeCreateReconciliationFailure(Exception exception)
    {
        // Preserve only fixed messages emitted by this reconciliation flow. Never forward an
        // arbitrary SDK, filesystem, or repository exception message into the preview.
        return exception.Message switch
        {
            "安定IDとmarkerは一致しましたが、Google側の作成フィールドが送信payloadと異なるため確定を保留します。"
                => "安定IDとmarkerは一致しましたが、Google側の作成フィールドが送信payloadと異なるため確定を保留します。",
            "安定IDが別のローカル予定に割り当てられているため、再照合を保留します。"
                => "安定IDが別のローカル予定に割り当てられているため、再照合を保留します。",
            "Googleの予定IDまたは非公開markerがintentと一致しないため保留しました。"
                => "Googleの予定IDまたは非公開markerがintentと一致しないため保留しました。",
            "Google予定にETagがなく、条件付き確定できません。"
                => "Google予定にETagがなく、条件付き確定できません。",
            "保存済み作成payloadを読み取れません。"
                => "保存済み作成payloadを読み取れません。操作を自動確定せず、同期センターで確認してください。",
            _ => GoogleSyncFailureClassifier.Classify(exception, "Preview").Message
        };
    }

    private static CreateReconciliationPreview ToCreateReconciliationPreview(
        CreateReconciliationCandidate candidate,
        bool canConfirm,
        string message) => new(
            candidate.Operation.LocalEventId,
            candidate.Operation.OperationId,
            candidate.Operation.State.ToString(),
            candidate.Operation.UpdatedAtUtcTicks,
            candidate.LocalEvent.UpdatedAt.UtcTicks,
            candidate.Operation.AccountBindingId!,
            candidate.Operation.CalendarId!,
            candidate.Remote.Id!,
            candidate.Operation.Marker,
            candidate.Remote.ETag!,
            candidate.LocalEvent.Title,
            candidate.Remote.Summary ?? "(件名なし)",
            candidate.LocalEvent.Start.ToString("O"),
            candidate.Remote.Start?.DateTimeDateTimeOffset?.ToString("O") ?? candidate.Remote.Start?.Date ?? "(日時なし)",
            canConfirm,
            message);

    private static bool SameCreateReconciliationPreview(CreateReconciliationPreview left, CreateReconciliationPreview right) =>
        left.CanConfirm && right.CanConfirm
        && left.LocalEventId == right.LocalEventId
        && left.OperationId == right.OperationId
        && left.State == right.State
        && left.OperationUpdatedAtUtcTicks == right.OperationUpdatedAtUtcTicks
        && left.CurrentLocalRevisionUtcTicks == right.CurrentLocalRevisionUtcTicks
        && left.AccountBindingId == right.AccountBindingId
        && left.CalendarId == right.CalendarId
        && left.StableRemoteId == right.StableRemoteId
        && left.Marker == right.Marker
        && left.RemoteETag == right.RemoteETag;

    private sealed record CreateReconciliationCandidate(SyncCreateOperation Operation, CalendarEvent LocalEvent, Event Remote);

    public async Task<SyncResult> RecordFailedSyncAsync(string message, bool keepHistory)
    {
        var result = new SyncResult(0, 0, 0, 0, 1, 0, 0, DateTimeOffset.Now, DateTimeOffset.Now, message);
        await SaveFailureDiagnosticsAsync([]);
        await SaveSyncResultAsync(result, keepHistory);
        return result;
    }

    public Task ClearSyncDiagnosticsAsync()
    {
        return Task.WhenAll(
            _repository.SaveSettingValueAsync(SyncLastResultKey, null),
            _repository.SaveSettingValueAsync(SyncHistoryKey, null),
            _repository.SaveSettingValueAsync(SyncLastFailuresKey, null));
    }

    public async Task<IReadOnlySet<string>> FindExistingEventIdsAsync(
        AppSettings settings,
        string calendarId,
        IEnumerable<string> eventIds,
        CancellationToken cancellationToken = default)
    {
        var client = await CreateBoundClientAsync(settings, cancellationToken);
        var existing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var eventId in eventIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var googleEvent = await client.GetEventAsync(calendarId, eventId, cancellationToken);
                if (!string.Equals(googleEvent.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
                {
                    existing.Add(eventId);
                }
            }
            catch (GoogleApiException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
            {
            }
        }

        return existing;
    }

    internal static GoogleNotFoundSyncAction ResolveNotFoundAction(CalendarEvent localEvent)
    {
        return GoogleNotFoundSyncAction.HoldForResolution;
    }

    internal static bool ShouldApplyRemoteChange(CalendarEvent? existingLocal, SyncConflictPolicy conflictPolicy)
    {
        return existingLocal?.IsDirty != true || conflictPolicy == SyncConflictPolicy.PreferGoogle;
    }

    private static void EnsureOAuthSettings(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.OAuthClientJsonPath) || !File.Exists(settings.OAuthClientJsonPath))
        {
            throw new InvalidOperationException("OAuth client JSONを設定してください。");
        }
    }

    private async Task<IGoogleCalendarClient> CreateBoundClientAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        EnsureOAuthSettings(settings);
        var client = await _googleCalendarApi.CreateClientAsync(settings.OAuthClientJsonPath!, cancellationToken);
        var primary = await GetVerifiablePrimaryCalendarAsync(client, cancellationToken);
        var binding = settings.GoogleCalendarSyncBinding;
        if (binding is null)
        {
            throw new GoogleCalendarBindingException(GoogleCalendarBindingIssue.ConfirmationRequired, primary);
        }

        if (!Guid.TryParseExact(binding.BindingId, "N", out _)
            || string.IsNullOrWhiteSpace(binding.PrimaryCalendarId))
        {
            throw new GoogleCalendarBindingException(GoogleCalendarBindingIssue.Unverifiable, primary);
        }

        if (!string.Equals(binding.PrimaryCalendarId, primary.Id, StringComparison.Ordinal))
        {
            throw new GoogleCalendarBindingException(GoogleCalendarBindingIssue.Mismatch, primary);
        }

        if (!string.Equals(binding.OAuthClientId, client.OAuthClientId, StringComparison.Ordinal))
        {
            throw new GoogleCalendarBindingException(GoogleCalendarBindingIssue.ReconfirmationRequired, primary);
        }

        if (binding.RequiresConfirmation)
        {
            throw new GoogleCalendarBindingException(GoogleCalendarBindingIssue.ReconfirmationRequired, primary);
        }

        return client;
    }

    private static async Task<GoogleCalendarInfo> GetVerifiablePrimaryCalendarAsync(
        IGoogleCalendarClient client,
        CancellationToken cancellationToken)
    {
        GoogleCalendarInfo primary;
        try
        {
            primary = await client.GetPrimaryCalendarAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new GoogleCalendarBindingException(GoogleCalendarBindingIssue.Unverifiable, innerException: exception);
        }

        if (!primary.IsPrimary
            || string.IsNullOrWhiteSpace(primary.Id)
            || string.Equals(primary.Id, GoogleCalendarDefaults.PrimaryCalendarId, StringComparison.OrdinalIgnoreCase))
        {
            throw new GoogleCalendarBindingException(GoogleCalendarBindingIssue.Unverifiable, primary);
        }

        return primary with { OAuthClientId = client.OAuthClientId };
    }

    private async Task<IReadOnlyList<string>> ResolveTargetCalendarIdsAsync(AppSettings settings)
    {
        return ResolveTargetCalendarIds(settings, await _repository.LoadDirtyEventsAsync());
    }

    private static IReadOnlyList<string> ResolveTargetCalendarIds(
        AppSettings settings,
        IEnumerable<CalendarEvent> dirtyEvents)
    {
        var ids = ResolveConfiguredTargetCalendarIds(settings).ToList();
        foreach (var calendarId in dirtyEvents
            .Select(item => item.CalendarId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal))
        {
            if (!ids.Contains(calendarId, StringComparer.Ordinal))
            {
                ids.Add(calendarId);
            }
        }

        return ids;
    }

    private static IReadOnlyList<string> ResolveConfiguredTargetCalendarIds(AppSettings settings)
    {
        var ids = settings.VisibleCalendarIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (ids.Length > 0)
        {
            return ids;
        }

        return [string.IsNullOrWhiteSpace(settings.ActiveCalendarId) ? GoogleCalendarDefaults.PrimaryCalendarId : settings.ActiveCalendarId];
    }

    private async Task<SyncPushSummary> PushDirtyEventsAsync(
        IGoogleCalendarClient client,
        string calendarId,
        ICollection<SyncFailureDiagnostic> failures,
        IReadOnlySet<string>? localIds,
        CancellationToken cancellationToken)
    {
        var dirtyEvents = (await _repository.LoadDirtyEventsAsync())
            .Where(e => e.CalendarId == calendarId)
            .Where(e => localIds is null || localIds.Contains(e.Id))
            .ToArray();
        Debug.WriteLine($"PushDirtyEvents count={dirtyEvents.Length}.");
        var ordered = dirtyEvents
            .OrderByDescending(item => item.IsRecurringMaster)
            .ThenBy(item => item.IsRecurrenceException)
            .ThenBy(item => item.UpdatedAt)
            .ToArray();
        var pushed = 0;
        var failed = 0;
        var conflicts = 0;
        var deleted = 0;
        var recreated = 0;

        foreach (var localEvent in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var operation = GetPushOperation(localEvent);
            var outcome = await TryPushEventAsync(localEvent, operation, failures, () => localEvent.IsRecurrenceException
                ? PushRecurrenceExceptionAsync(client, calendarId, localEvent, cancellationToken)
                : PushNormalEventAsync(client, calendarId, localEvent, cancellationToken),
                _logger);
            if (!outcome.Success)
            {
                failed++;
                conflicts += outcome.IsConflict ? 1 : 0;
                continue;
            }

            pushed++;
            deleted += outcome.Deleted ? 1 : 0;
            recreated += outcome.Recreated ? 1 : 0;
        }

        return new SyncPushSummary(pushed, failed, conflicts, deleted, recreated);
    }

    private static async Task<SyncPushOutcome> TryPushEventAsync(
        CalendarEvent localEvent,
        string operation,
        ICollection<SyncFailureDiagnostic> failures,
        Func<Task<SyncPushOutcome>> push,
        IAppLogger? logger)
    {
        try
        {
            return await push();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Error details are recorded in sync diagnostics by the caller.
            logger?.LogError(ex, $"Google Calendar push failed: {operation}");
            var diagnostic = CreateFailureDiagnostic(localEvent, operation, ex);
            var preconditionFailed = ex is GoogleApiException { HttpStatusCode: System.Net.HttpStatusCode.PreconditionFailed };
            failures.Add(preconditionFailed
                ? diagnostic with { FailureCategory = "PreconditionFailed", FailureReason = "Google event changed after the sync plan; local deletion or update was held." }
                : diagnostic);
            return preconditionFailed ? SyncPushOutcome.PreconditionConflict : SyncPushOutcome.Failed;
        }
    }

    private async Task<SyncPushOutcome> PushNormalEventAsync(
        IGoogleCalendarClient client,
        string calendarId,
        CalendarEvent localEvent,
        CancellationToken cancellationToken,
        Event? plannedRemoteEvent = null,
        string? accountBindingId = null,
        string? primaryCalendarId = null)
    {
        if (localEvent.IsDeleted)
        {
            if (string.IsNullOrWhiteSpace(localEvent.GoogleEventId))
            {
                if (accountBindingId is not null && primaryCalendarId is not null)
                {
                    return await DeleteUnlinkedCreateAsync(client, calendarId, primaryCalendarId, accountBindingId, localEvent, cancellationToken);
                }

                await _repository.MarkSyncedAsync(localEvent);
                return SyncPushOutcome.DeletedEvent;
            }

            if (string.Equals(plannedRemoteEvent?.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
            {
                await _repository.MarkSyncedAsync(localEvent);
                return SyncPushOutcome.DeletedEvent;
            }

            await DeleteEventConditionallyAsync(
                client,
                calendarId,
                localEvent.GoogleEventId,
                plannedRemoteEvent?.ETag ?? localEvent.LastSyncedGoogleEtag,
                cancellationToken);
            await _repository.MarkSyncedAsync(localEvent);
            return SyncPushOutcome.DeletedEvent;
        }

        var localPayload = GoogleEventMapper.ToGoogleEvent(localEvent);
        localEvent.GoogleReminderMetadata = GoogleEventMapper.FromGoogleEvent(localPayload, calendarId).GoogleReminderMetadata;


        if (string.IsNullOrWhiteSpace(localEvent.GoogleEventId))
        {
            if (accountBindingId is null || primaryCalendarId is null)
            {
                throw new InvalidOperationException("A new event requires an explicit bound create intent.");
            }

            return await PushNewEventWithStableIdAsync(
                client, calendarId, primaryCalendarId, accountBindingId, localEvent, localPayload, cancellationToken);
        }

        var remoteEvent = plannedRemoteEvent ?? await client.GetEventAsync(calendarId, localEvent.GoogleEventId, cancellationToken);
        ApplyAppOwnedFields(remoteEvent, localPayload, includeOriginalStartTime: false, includeRecurrence: true);
        var updated = await UpdateEventAsync(client, calendarId, localEvent.GoogleEventId, remoteEvent, remoteEvent.ETag, cancellationToken);
        if (!string.IsNullOrWhiteSpace(accountBindingId) && !string.IsNullOrWhiteSpace(updated.ETag))
        {
            var committed = await _repository.TryCommitMergedTextEventAsync(
                localEvent.Id, accountBindingId, calendarId, localEvent.GoogleEventId, localEvent.UpdatedAt.UtcTicks,
                updated.ETag, JsonSerializer.Serialize(updated), localEvent.Title, localEvent.Location, localEvent.Description,
                updated.Summary, updated.Location, updated.Description, CreateAppFieldsMatch(localPayload, updated),
                sentLocal: localEvent);
            if (!committed)
            {
                throw new InvalidOperationException("Google update succeeded but the local revision or snapshot commit changed before it could be saved.");
            }
        }
        else
        {
            await _repository.MarkSyncedAsync(localEvent, lastSyncedGoogleEtag: updated.ETag);
        }
        Debug.WriteLine("Push update succeeded and marked synced.");
        return SyncPushOutcome.Pushed;
    }

    private async Task<SyncPushOutcome> DeleteUnlinkedCreateAsync(
        IGoogleCalendarClient client,
        string requestedCalendarId,
        string primaryCalendarId,
        string accountBindingId,
        CalendarEvent localEvent,
        CancellationToken cancellationToken)
    {
        var operations = (await _repository.LoadSyncCreateOperationsAsync(localEvent.Id))
            .Where(item => item.State != SyncCreateOperationState.Confirmed)
            .ToArray();
        if (operations.Length == 0)
        {
            await _repository.MarkSyncedAsync(localEvent);
            return SyncPushOutcome.DeletedEvent;
        }
        if (operations.Length != 1)
        {
            throw new InvalidOperationException("削除対象予定のCreate intentが一意でないため、削除を保留しました。");
        }

        var operation = operations[0];
        if (operation.State is SyncCreateOperationState.PendingBinding or SyncCreateOperationState.Ready)
        {
            if (!await _repository.CancelUnsentDeletedSyncCreateOperationAsync(
                    operation, operation.UpdatedAtUtcTicks, localEvent.UpdatedAt.UtcTicks))
            {
                throw new InvalidOperationException("新規予定の削除と送信claimが競合したため、送信状態を次回同期で確認します。");
            }
            return SyncPushOutcome.DeletedEvent;
        }

        var canonicalCalendarId = string.Equals(requestedCalendarId, GoogleCalendarDefaults.PrimaryCalendarId, StringComparison.Ordinal)
            ? primaryCalendarId
            : requestedCalendarId;
        if (!string.Equals(operation.AccountBindingId, accountBindingId, StringComparison.Ordinal)
            || !string.Equals(operation.CalendarId, canonicalCalendarId, StringComparison.Ordinal)
            || !string.Equals(operation.RemoteEventId, operation.OperationId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("削除対象のCreate intentが現在のアカウント・カレンダーと一致しないため保留しました。");
        }

        if (operation.State is SyncCreateOperationState.InFlight or SyncCreateOperationState.OutcomeUnknown)
        {
            await TryRecoverCreateAsync(client, operation.CalendarId!, operation, null, cancellationToken);
        }
        else if (operation.State != SyncCreateOperationState.Confirmed)
        {
            throw new InvalidOperationException("削除対象Createは安全に照合できない状態です。同期センターで確認してください。");
        }

        var remote = await client.GetEventAsync(operation.CalendarId!, operation.RemoteEventId!, cancellationToken);
        if (string.Equals(remote.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Google側で取消済みの予定をCreate成功として確定できないため、削除状態を保留しました。");
        }
        ValidateCreateResponse(remote, operation);
        if (!string.Equals(remote.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
        {
            await DeleteEventConditionallyAsync(client, operation.CalendarId!, operation.RemoteEventId!, remote.ETag, cancellationToken);
        }

        await _repository.MarkSyncedAsync(localEvent);
        return SyncPushOutcome.DeletedEvent;
    }

    private async Task<SyncPushOutcome> PushNewEventWithStableIdAsync(
        IGoogleCalendarClient client,
        string requestedCalendarId,
        string primaryCalendarId,
        string accountBindingId,
        CalendarEvent localEvent,
        Event localPayload,
        CancellationToken cancellationToken)
    {
        var operations = (await _repository.LoadSyncCreateOperationsAsync(localEvent.Id))
            .Where(item => item.State != SyncCreateOperationState.Confirmed)
            .ToArray();
        if (operations.Length != 1)
        {
            throw new InvalidOperationException("新規予定の同期intentが一意に確認できないため保留しました。");
        }

        var operation = operations[0];
        if (!string.Equals(operation.LocalCalendarId, localEvent.CalendarId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("新規予定の保存後にローカルカレンダーが移動したため、元カレンダーとの同期結果を確認するまで保留しました。");
        }
        var calendarId = string.Equals(requestedCalendarId, GoogleCalendarDefaults.PrimaryCalendarId, StringComparison.Ordinal)
            ? primaryCalendarId
            : requestedCalendarId;
        localPayload.Id = operation.OperationId;
        localPayload.ExtendedProperties = new Event.ExtendedPropertiesData
        {
            Private__ = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CreateMarkerPropertyKey] = operation.Marker
            }
        };
        var payloadJson = JsonSerializer.Serialize(localPayload);

        if (operation.State is SyncCreateOperationState.PendingBinding or SyncCreateOperationState.Ready)
        {
            if (operation.State == SyncCreateOperationState.Ready
                && (!string.Equals(operation.AccountBindingId, accountBindingId, StringComparison.Ordinal)
                    || !string.Equals(operation.CalendarId, calendarId, StringComparison.Ordinal)
                    || !string.Equals(operation.RemoteEventId, operation.OperationId, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("新規予定の同期intentが別アカウントまたは別カレンダーに結び付いているため保留しました。");
            }

            var expectedRevision = operation.LocalRevisionUtcTicks;
            var prepared = operation with
            {
                AccountBindingId = accountBindingId,
                CalendarId = calendarId,
                RemoteEventId = operation.OperationId,
                LocalRevisionUtcTicks = localEvent.UpdatedAt.UtcTicks,
                State = SyncCreateOperationState.Ready,
                PayloadJson = payloadJson,
                Diagnostic = null
            };
            if (!await _repository.TryPrepareSyncCreateOperationAsync(prepared, operation.UpdatedAtUtcTicks, expectedRevision))
            {
                throw new InvalidOperationException("新規予定が同期準備中に変更されたため、次回同期へ保留しました。");
            }

            operation = (await _repository.LoadSyncCreateOperationsAsync(localEvent.Id))
                .Single(item => item.State != SyncCreateOperationState.Confirmed);
            var inFlight = operation with { State = SyncCreateOperationState.InFlight, Diagnostic = null };
            if (!await _repository.TryUpdateSyncCreateOperationAsync(inFlight, operation.UpdatedAtUtcTicks))
            {
                throw new InvalidOperationException("新規予定の送信claimを取得できませんでした。");
            }

            operation = (await _repository.LoadSyncCreateOperationsAsync(localEvent.Id))
                .Single(item => item.State != SyncCreateOperationState.Confirmed);
            try
            {
                var persistedPayload = JsonSerializer.Deserialize<Event>(operation.PayloadJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new InvalidOperationException("永続化済みCreate payloadを復元できません。");
                var inserted = await client.InsertEventAsync(calendarId, persistedPayload, cancellationToken);
                ValidateCreateResponse(inserted, operation);
                await CompleteCreateAsync(operation, inserted);
                return SyncPushOutcome.Pushed;
            }
            catch (OperationCanceledException)
            {
                await MoveCreateToOutcomeUnknownAsync(operation, "通信がキャンセルされ、Google側の登録結果が不明です。同じIDを確認してから再開します。");
                throw;
            }
            catch (CreateRemoteMismatchException)
            {
                throw;
            }
            catch (Exception insertException)
            {
                operation = await MoveCreateToOutcomeUnknownAsync(operation, "Googleへの送信結果を確認できません。同じ安定IDを照合します。");
                return await TryRecoverCreateAsync(client, calendarId, operation, insertException, cancellationToken);
            }
        }

        if (operation.State is SyncCreateOperationState.InFlight or SyncCreateOperationState.OutcomeUnknown)
        {
            return await TryRecoverCreateAsync(client, calendarId, operation, null, cancellationToken);
        }

        throw new InvalidOperationException("新規予定のintentは送信可能な状態ではありません。同期センターで確認してください。");
    }

    private async Task<SyncPushOutcome> TryRecoverCreateAsync(
        IGoogleCalendarClient client,
        string calendarId,
        SyncCreateOperation operation,
        Exception? previousFailure,
        CancellationToken cancellationToken)
    {
        try
        {
            var remote = await client.GetEventAsync(calendarId, operation.OperationId, cancellationToken);
            ValidateCreateResponse(remote, operation);
            await CompleteCreateAsync(operation, remote);
            return SyncPushOutcome.Pushed;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (CreateRemoteMismatchException)
        {
            throw;
        }
        catch (Exception recoveryException)
        {
            if (operation.State == SyncCreateOperationState.InFlight)
            {
                operation = await MoveCreateToOutcomeUnknownAsync(operation,
                    "Googleへの登録結果を同じ安定IDで確認できず保留しています。別IDでの再登録は行いません。");
            }

            var reason = recoveryException is GoogleApiException { HttpStatusCode: System.Net.HttpStatusCode.NotFound }
                ? "登録結果不明の予定が同じ安定IDで見つかりません。重複防止のため再登録せず、利用者の確認が必要です。"
                : "登録結果不明の予定を安定IDとmarkerで確認できません。別IDでの再登録は行いません。";
            throw new InvalidOperationException(reason, previousFailure is null ? recoveryException : new AggregateException(previousFailure, recoveryException));
        }
    }

    private async Task CompleteCreateAsync(SyncCreateOperation operation, Event remote)
    {
        if (string.IsNullOrWhiteSpace(remote.ETag))
        {
            throw new InvalidOperationException("Googleの作成応答にETagがないためintentを確定できません。");
        }

        var sentPayload = JsonSerializer.Deserialize<Event>(operation.PayloadJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("永続化済みCreate payloadを復元できません。");
        var fieldsMatch = CreateAppFieldsMatch(sentPayload, remote);
        var completed = operation with
        {
            State = fieldsMatch ? SyncCreateOperationState.Confirmed : SyncCreateOperationState.Held,
            Diagnostic = fieldsMatch ? null : "Google作成応答のアプリ管理フィールドが送信payloadと異なります。remote snapshotを保存し、dirtyを保持して自動上書きを保留しました。"
        };
        if (!await _repository.CompleteSyncCreateOperationAsync(completed, operation.UpdatedAtUtcTicks, remote.ETag,
                JsonSerializer.Serialize(remote)))
        {
            await MoveCreateToOutcomeUnknownAsync(operation,
                "Google側の作成を確認しましたが、ローカル確定ができませんでした。同じIDで再照合します。");
            throw new InvalidOperationException("Google側の作成後にローカルの原子的確定ができませんでした。");
        }

        if (!fieldsMatch)
        {
            throw new CreateRemoteMismatchException(completed.Diagnostic!);
        }
    }

    private static bool CreateAppFieldsMatch(Event sent, Event remote)
    {
        var sentLocal = GoogleEventMapper.FromGoogleEvent(sent, "snapshot-compare");
        var remoteLocal = GoogleEventMapper.FromGoogleEvent(remote, "snapshot-compare");
        return string.Equals(sentLocal.Title, remoteLocal.Title, StringComparison.Ordinal)
            && string.Equals(sentLocal.Description, remoteLocal.Description, StringComparison.Ordinal)
            && string.Equals(sentLocal.Location, remoteLocal.Location, StringComparison.Ordinal)
            && string.Equals(sentLocal.ColorId, remoteLocal.ColorId, StringComparison.Ordinal)
            && sentLocal.Start.UtcTicks == remoteLocal.Start.UtcTicks
            && sentLocal.End.UtcTicks == remoteLocal.End.UtcTicks
            && sentLocal.IsAllDay == remoteLocal.IsAllDay
            && string.Equals(sentLocal.StartTimeZoneId, remoteLocal.StartTimeZoneId, StringComparison.Ordinal)
            && string.Equals(sentLocal.EndTimeZoneId, remoteLocal.EndTimeZoneId, StringComparison.Ordinal)
            && string.Equals(sentLocal.RecurrenceJson, remoteLocal.RecurrenceJson, StringComparison.Ordinal)
            && sentLocal.IsTodoLike == remoteLocal.IsTodoLike
            && sentLocal.EffectiveAppReminderMinutesBeforeStart.SequenceEqual(remoteLocal.EffectiveAppReminderMinutesBeforeStart)
            && sentLocal.GoogleEmailReminderMinutesBeforeStart.SequenceEqual(remoteLocal.GoogleEmailReminderMinutesBeforeStart);
    }

    private sealed class CreateRemoteMismatchException(string message) : InvalidOperationException(message);

    private async Task<SyncCreateOperation> MoveCreateToOutcomeUnknownAsync(SyncCreateOperation operation, string diagnostic)
    {
        var unknown = operation with { State = SyncCreateOperationState.OutcomeUnknown, Diagnostic = diagnostic };
        if (!await _repository.TryUpdateSyncCreateOperationAsync(unknown, operation.UpdatedAtUtcTicks))
        {
            return (await _repository.LoadSyncCreateOperationsAsync(operation.LocalEventId)).Single();
        }

        return (await _repository.LoadSyncCreateOperationsAsync(operation.LocalEventId)).Single();
    }

    private static void ValidateCreateResponse(Event remote, SyncCreateOperation operation)
    {
        var privateProperties = remote.ExtendedProperties?.Private__;
        if (string.Equals(remote.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(remote.Id, operation.OperationId, StringComparison.Ordinal)
            || privateProperties is null
            || !privateProperties.TryGetValue(CreateMarkerPropertyKey, out var marker)
            || !string.Equals(marker, operation.Marker, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Googleの予定IDまたは非公開markerがintentと一致しないため保留しました。");
        }
    }

    private static void ApplyAppOwnedFields(Event destination, Event source, bool includeOriginalStartTime, bool includeRecurrence)
    {
        destination.Summary = source.Summary;
        destination.Description = source.Description;
        destination.Location = source.Location;
        destination.ColorId = source.ColorId;
        destination.Start = source.Start;
        destination.End = source.End;
        destination.Status = source.Status;
        destination.Reminders = source.Reminders;
        if (includeRecurrence)
        {
            destination.Recurrence = source.Recurrence?.ToArray();
        }
        if (includeOriginalStartTime)
        {
            destination.OriginalStartTime = source.OriginalStartTime;
        }
    }

    private static Task<Event> UpdateEventAsync(
        IGoogleCalendarClient client,
        string calendarId,
        string eventId,
        Event googleEvent,
        string? etag,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(etag))
        {
            throw new InvalidOperationException("Google ETag is required to safely update an existing event.");
        }

        if (client is not IConditionalGoogleCalendarClient conditionalClient)
        {
            throw new NotSupportedException("This Google Calendar client cannot perform conditional updates.");
        }

        return conditionalClient.UpdateEventAsync(calendarId, eventId, googleEvent, cancellationToken, etag);
    }

    private static Task DeleteEventConditionallyAsync(
        IGoogleCalendarClient client,
        string calendarId,
        string eventId,
        string? etag,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(etag))
        {
            throw new InvalidOperationException("Google ETag is required to safely delete an existing event.");
        }

        if (client is not IConditionalGoogleCalendarClient conditionalClient)
        {
            throw new NotSupportedException("This Google Calendar client cannot perform conditional deletions.");
        }

        return conditionalClient.DeleteEventConditionallyAsync(calendarId, eventId, etag, cancellationToken);
    }

    private async Task<SyncPushOutcome> PushRecurrenceExceptionAsync(
        IGoogleCalendarClient client,
        string calendarId,
        CalendarEvent localEvent,
        CancellationToken cancellationToken,
        Event? plannedRemoteEvent = null)
    {
        var recurringEventId = await ResolveRecurringEventIdAsync(localEvent);
        if (string.IsNullOrWhiteSpace(recurringEventId))
        {
            throw new InvalidOperationException("Recurring parent Google event ID could not be resolved.");
        }

        var remoteEventId = localEvent.GoogleEventId;
        if (string.IsNullOrWhiteSpace(remoteEventId))
        {
            remoteEventId = await ResolveRemoteOccurrenceIdAsync(client, calendarId, recurringEventId, localEvent, cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(remoteEventId))
        {
            throw new InvalidOperationException("Recurring occurrence Google event ID could not be resolved.");
        }

        if (localEvent.IsDeleted)
        {
            if (string.Equals(plannedRemoteEvent?.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
            {
                await _repository.MarkSyncedAsync(localEvent, remoteEventId);
                return SyncPushOutcome.DeletedEvent;
            }

            try
            {
                await DeleteEventConditionallyAsync(
                    client,
                    calendarId,
                    remoteEventId,
                    plannedRemoteEvent?.ETag ?? localEvent.LastSyncedGoogleEtag,
                    cancellationToken);
            }
            catch (Exception ex) when (IsNotFound(ex))
            {
                // Deleting a recurring master may also remove this exception remotely.
                // The absent occurrence already satisfies the local tombstone's intent.
            }
            await _repository.MarkSyncedAsync(localEvent, remoteEventId);
            return SyncPushOutcome.DeletedEvent;
        }

        try
        {
            var remoteEvent = plannedRemoteEvent ?? await client.GetEventAsync(calendarId, remoteEventId, cancellationToken);
            ApplyAppOwnedFields(remoteEvent, GoogleEventMapper.ToGoogleEvent(localEvent), includeOriginalStartTime: true, includeRecurrence: false);
            localEvent.GoogleReminderMetadata = GoogleEventMapper.FromGoogleEvent(remoteEvent, calendarId).GoogleReminderMetadata;
            var updated = await UpdateEventAsync(client, calendarId, remoteEventId, remoteEvent, remoteEvent.ETag, cancellationToken);
            await _repository.MarkSyncedAsync(localEvent, remoteEventId, updated.ETag);
            return SyncPushOutcome.Pushed;
        }
        catch (GoogleApiException ex) when (IsNotFound(ex))
        {
            throw;
        }
    }

    private static bool IsNotFound(Exception ex)
    {
        return ex is GoogleApiException { HttpStatusCode: System.Net.HttpStatusCode.NotFound }
            || ex is KeyNotFoundException;
    }

    private static async Task<Event?> FindExactRemoteMatchAsync(
        IGoogleCalendarClient client,
        string calendarId,
        CalendarEvent localEvent,
        CancellationToken cancellationToken)
    {
        string? pageToken = null;
        do
        {
            var page = await client.ListEventsAsync(
                new GoogleEventListRequest(
                    calendarId,
                    SyncToken: null,
                    pageToken,
                    localEvent.Start.AddDays(-1),
                    ShowDeleted: false,
                    SingleEvents: false,
                    MaxResults: 2500),
                cancellationToken);
            var match = page.Items.FirstOrDefault(item => IsExactRemoteMatch(item, localEvent));
            if (!string.IsNullOrWhiteSpace(match?.Id))
            {
                return match;
            }

            pageToken = page.NextPageToken;
        }
        while (!string.IsNullOrWhiteSpace(pageToken));

        return null;
    }

    private static bool IsExactRemoteMatch(Event googleEvent, CalendarEvent localEvent)
    {
        if (string.Equals(googleEvent.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var remote = GoogleEventMapper.FromGoogleEvent(googleEvent, localEvent.CalendarId);
        return string.Equals(remote.Title, localEvent.Title, StringComparison.Ordinal)
            && string.Equals(remote.Location ?? "", localEvent.Location ?? "", StringComparison.Ordinal)
            && remote.Start == localEvent.Start
            && remote.End == localEvent.End;
    }

    private async Task<string?> ResolveRecurringEventIdAsync(CalendarEvent localEvent)
    {
        if (!string.IsNullOrWhiteSpace(localEvent.RecurringEventId))
        {
            return localEvent.RecurringEventId;
        }

        var parent = await _repository.FindMasterByIdAsync(localEvent.RecurringParentId);
        return parent?.GoogleEventId;
    }

    private static async Task<string?> ResolveRemoteOccurrenceIdAsync(
        IGoogleCalendarClient client,
        string calendarId,
        string recurringEventId,
        CalendarEvent localEvent,
        CancellationToken cancellationToken)
    {
        if (localEvent.OriginalStart is null)
        {
            return null;
        }

        var instances = await client.ListInstancesAsync(
            calendarId,
            recurringEventId,
            localEvent.OriginalStart.Value.AddDays(-1),
            localEvent.OriginalStart.Value.AddDays(1),
            showDeleted: true,
            maxResults: 20,
            cancellationToken);

        var matches = instances
            .Where(item => MatchesOriginalStart(item, localEvent.OriginalStart.Value, localEvent.IsAllDay))
            .Take(2)
            .ToArray();
        return matches.Length == 1 ? matches[0].Id : null;
    }

    private static IReadOnlyList<SyncPlanItem> BuildSyncPlan(
        IReadOnlyList<CalendarEvent> dirtyEvents,
        IReadOnlyList<Event> remoteEvents,
        SyncConflictPolicy conflictPolicy,
        RemoteSyncMode remoteSyncMode)
    {
        var dirtyByGoogleId = dirtyEvents
            .Where(item => !string.IsNullOrWhiteSpace(item.GoogleEventId))
            .ToDictionary(item => item.GoogleEventId!, StringComparer.Ordinal);
        var plannedLocalIds = new HashSet<string>(StringComparer.Ordinal);
        var plan = new List<SyncPlanItem>();

        foreach (var remoteEvent in remoteEvents)
        {
            if (string.IsNullOrWhiteSpace(remoteEvent.Id))
            {
                continue;
            }

            if (dirtyByGoogleId.TryGetValue(remoteEvent.Id, out var dirtyLocal))
            {
                plannedLocalIds.Add(dirtyLocal.Id);
                var remoteIsUnchanged = !string.IsNullOrWhiteSpace(dirtyLocal.LastSyncedGoogleEtag)
                    && string.Equals(dirtyLocal.LastSyncedGoogleEtag, remoteEvent.ETag, StringComparison.Ordinal);
                plan.Add(new SyncPlanItem(
                    remoteIsUnchanged
                        ? SyncPlanAction.PushLocal
                        : conflictPolicy switch
                    {
                        SyncConflictPolicy.SkipLocalDirty => SyncPlanAction.SkipConflict,
                        SyncConflictPolicy.PreferLocal => SyncPlanAction.PushLocal,
                        SyncConflictPolicy.PreferGoogle => SyncPlanAction.PullRemote,
                        _ => throw new ArgumentOutOfRangeException(nameof(conflictPolicy))
                    },
                    dirtyLocal,
                    remoteEvent,
                    IsConflict: !remoteIsUnchanged));
                continue;
            }

            plan.Add(new SyncPlanItem(SyncPlanAction.PullRemote, null, remoteEvent, IsConflict: false));
        }

        foreach (var dirtyLocal in dirtyEvents.Where(item => !plannedLocalIds.Contains(item.Id)))
        {
            plan.Add(new SyncPlanItem(SyncPlanAction.PushLocal, dirtyLocal, null, IsConflict: false));
        }

        var newRecurringMasterIds = dirtyEvents
            .Where(item => item.IsRecurringMaster && string.IsNullOrWhiteSpace(item.GoogleEventId))
            .Select(item => item.Id)
            .ToHashSet(StringComparer.Ordinal);
        return plan
            .OrderBy(item => item.LocalEvent switch
            {
                { IsRecurringMaster: true, GoogleEventId: null } => 0,
                { IsRecurrenceException: true, RecurringParentId: not null } exception
                    when newRecurringMasterIds.Contains(exception.RecurringParentId) => 1,
                { IsRecurringMaster: true } => 3,
                { IsRecurrenceException: true } => 4,
                _ => 2
            })
            .ThenBy(item => item.LocalEvent?.UpdatedAt ?? DateTimeOffset.MinValue)
            .ToArray();
    }

    private async Task<TextMergeExecutionResult> TryMergeTextConflictAsync(
        IGoogleCalendarClient client,
        string calendarId,
        string accountBindingId,
        CalendarEvent local,
        Event remote,
        SyncConflictPolicy conflictPolicy,
        CancellationToken cancellationToken,
        bool isPreview = false,
        ICollection<SyncFailureDiagnostic>? failures = null)
    {
        if (string.IsNullOrWhiteSpace(local.GoogleEventId)
            || !string.Equals(local.CalendarId, calendarId, StringComparison.Ordinal)
            || !string.Equals(remote.Id, local.GoogleEventId, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(remote.ETag)
            || string.Equals(remote.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
        {
            return TextMergeExecutionResult.SkippedUntrustedBaseline;
        }

        var snapshot = await _repository.FindSyncEventSnapshotAsync(
            local.Id, accountBindingId, calendarId, local.GoogleEventId);
        if (snapshot is null || snapshot.SchemaVersion != 2
            || !string.Equals(snapshot.ETag, local.LastSyncedGoogleEtag, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(snapshot.FieldsJson))
        {
            return TextMergeExecutionResult.SkippedUntrustedBaseline;
        }

        Event? baselineGoogle;
        try
        {
            baselineGoogle = JsonSerializer.Deserialize<Event>(snapshot.FieldsJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            return TextMergeExecutionResult.SkippedUntrustedBaseline;
        }
        if (baselineGoogle is null
            || !string.Equals(baselineGoogle.Id, local.GoogleEventId, StringComparison.Ordinal)
            || !string.Equals(baselineGoogle.ETag, snapshot.ETag, StringComparison.Ordinal))
        {
            return TextMergeExecutionResult.SkippedUntrustedBaseline;
        }

        var baseline = GoogleEventMapper.FromGoogleEvent(baselineGoogle, calendarId);
        var currentRemote = GoogleEventMapper.FromGoogleEvent(remote, calendarId);
        if (!IsTextOnlyMergeCandidate(baseline, local, currentRemote))
        {
            return HasUnsupportedConcurrentChanges(baseline, local, currentRemote)
                ? TextMergeExecutionResult.SkippedUnsupportedFields
                : TextMergeExecutionResult.NotApplicable;
        }

        var merged = ThreeWayTextMerge.Merge(
            baseline.Title, local.Title, currentRemote.Title,
            baseline.Location, local.Location, currentRemote.Location,
            baseline.Description, local.Description, currentRemote.Description);
        if (merged.HasConflicts && conflictPolicy == SyncConflictPolicy.SkipLocalDirty)
        {
            return TextMergeExecutionResult.SkippedConflict;
        }

        var title = merged.ConflictingFields.Contains(nameof(CalendarEvent.Title), StringComparer.Ordinal)
            && conflictPolicy == SyncConflictPolicy.PreferGoogle ? currentRemote.Title : merged.Title;
        var location = merged.ConflictingFields.Contains(nameof(CalendarEvent.Location), StringComparer.Ordinal)
            && conflictPolicy == SyncConflictPolicy.PreferGoogle ? currentRemote.Location : merged.Location;
        var description = merged.ConflictingFields.Contains(nameof(CalendarEvent.Description), StringComparer.Ordinal)
            && conflictPolicy == SyncConflictPolicy.PreferGoogle ? currentRemote.Description : merged.Description;

        if (isPreview)
        {
            if (!await IsCurrentTextMergeInputAsync(local, snapshot, accountBindingId, calendarId, cancellationToken))
            {
                return TextMergeExecutionResult.SkippedLocalChanged;
            }
            return TextMergeExecutionResult.Applied;
        }

        try
        {
            // Clone the current Google object, then alter only the three supported text fields.
            // Attendees, reminders, conference data, extended properties and other Google-owned values survive.
            var payload = JsonSerializer.Deserialize<Event>(JsonSerializer.Serialize(remote),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidOperationException("Remote event could not be cloned for a conditional merge.");
            payload.Summary = title;
            payload.Location = location;
            payload.Description = description;
            if (!await IsCurrentTextMergeInputAsync(local, snapshot, accountBindingId, calendarId, cancellationToken))
            {
                return TextMergeExecutionResult.SkippedLocalChanged;
            }
            var updated = await UpdateEventAsync(client, calendarId, remote.Id!, payload, remote.ETag, cancellationToken);
            if (!string.Equals(updated.Id, remote.Id, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(updated.ETag))
            {
                throw new InvalidOperationException("Conditional merge response did not retain the remote event identity and ETag.");
            }

            var committed = await _repository.TryCommitMergedTextEventAsync(
                local.Id, accountBindingId, calendarId, local.GoogleEventId, local.UpdatedAt.UtcTicks,
                updated.ETag, JsonSerializer.Serialize(updated), title ?? string.Empty, location, description,
                updated.Summary, updated.Location, updated.Description, CreateAppFieldsMatch(payload, updated), sentLocal: local);
            if (!committed)
            {
                throw new InvalidOperationException("Remote text merge succeeded but the local revision changed before its atomic snapshot commit.");
            }

            return TextMergeExecutionResult.Applied;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger?.LogError(exception, $"Conditional text merge failed for local event {local.Id}.");
            failures?.Add(CreateFailureDiagnostic(local, "ThreeWayTextMerge", exception,
                "条件付きテキスト統合を確定できませんでした。ローカル変更と基準snapshotを保持しています。"));
            return TextMergeExecutionResult.Failed;
        }
    }

    private async Task<bool> IsCurrentTextMergeInputAsync(
        CalendarEvent plannedLocal,
        SyncEventSnapshot plannedSnapshot,
        string accountBindingId,
        string calendarId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var latestLocal = await _repository.FindEventByIdAsync(plannedLocal.Id);
        if (latestLocal is null
            || latestLocal.UpdatedAt.UtcTicks != plannedLocal.UpdatedAt.UtcTicks
            || !latestLocal.IsDirty
            || latestLocal.IsDeleted
            || !string.Equals(latestLocal.Id, plannedLocal.Id, StringComparison.Ordinal)
            || !string.Equals(latestLocal.CalendarId, calendarId, StringComparison.Ordinal)
            || !string.Equals(latestLocal.GoogleEventId, plannedLocal.GoogleEventId, StringComparison.Ordinal)
            || !string.Equals(latestLocal.LastSyncedGoogleEtag, plannedLocal.LastSyncedGoogleEtag, StringComparison.Ordinal))
        {
            return false;
        }

        var latestSnapshot = await _repository.FindSyncEventSnapshotAsync(
            plannedLocal.Id, accountBindingId, calendarId, plannedLocal.GoogleEventId ?? string.Empty);
        return latestSnapshot is not null
            && latestSnapshot.SchemaVersion == plannedSnapshot.SchemaVersion
            && string.Equals(latestSnapshot.ETag, plannedSnapshot.ETag, StringComparison.Ordinal)
            && string.Equals(latestSnapshot.FieldsJson, plannedSnapshot.FieldsJson, StringComparison.Ordinal);
    }

    private static bool IsTextOnlyMergeCandidate(CalendarEvent baseline, CalendarEvent local, CalendarEvent remote)
    {
        if (!local.IsDirty || local.IsDeleted || local.IsTodoLike || baseline.IsTodoLike || remote.IsTodoLike
            || HasRecurrence(local) || HasRecurrence(baseline) || HasRecurrence(remote)
            || !string.Equals(local.GoogleEventId, remote.GoogleEventId, StringComparison.Ordinal))
        {
            return false;
        }

        return SameNonTextFields(baseline, local) && SameNonTextFields(baseline, remote);
    }

    private static bool HasRecurrence(CalendarEvent item) => item.IsRecurrenceException
        || item.IsGeneratedOccurrence || !string.IsNullOrWhiteSpace(item.RecurrenceJson)
        || !string.IsNullOrWhiteSpace(item.RecurringEventId)
        || !string.IsNullOrWhiteSpace(item.RecurringParentId);

    private static bool SameNonTextFields(CalendarEvent left, CalendarEvent right) =>
        left.Start.UtcTicks == right.Start.UtcTicks
        && left.End.UtcTicks == right.End.UtcTicks
        && left.IsAllDay == right.IsAllDay
        && string.Equals(left.StartTimeZoneId, right.StartTimeZoneId, StringComparison.Ordinal)
        && string.Equals(left.EndTimeZoneId, right.EndTimeZoneId, StringComparison.Ordinal)
        && string.Equals(left.ColorId, right.ColorId, StringComparison.Ordinal)
        && string.Equals(left.RecurrenceJson, right.RecurrenceJson, StringComparison.Ordinal)
        && left.IsDeleted == right.IsDeleted
        && left.IsTodoLike == right.IsTodoLike
        && left.ReminderMinutesBeforeStart == right.ReminderMinutesBeforeStart
        && left.IsAppReminderEnabled == right.IsAppReminderEnabled
        && left.IsGoogleEmailReminderEnabled == right.IsGoogleEmailReminderEnabled
        && left.EffectiveAppReminderMinutesBeforeStart.SequenceEqual(right.EffectiveAppReminderMinutesBeforeStart)
        && left.EffectiveGoogleEmailReminderMinutesBeforeStart.SequenceEqual(right.EffectiveGoogleEmailReminderMinutesBeforeStart)
        && left.IsRecurrenceException == right.IsRecurrenceException
        && string.Equals(left.RecurringEventId, right.RecurringEventId, StringComparison.Ordinal)
        && left.OriginalStart?.UtcTicks == right.OriginalStart?.UtcTicks;

    private static bool HasUnsupportedConcurrentChanges(CalendarEvent baseline, CalendarEvent local, CalendarEvent remote)
    {
        var localTextChanged = !SameTextFields(baseline, local);
        var remoteTextChanged = !SameTextFields(baseline, remote);
        var localNonTextChanged = !SameNonTextFields(baseline, local);
        var remoteNonTextChanged = !SameNonTextFields(baseline, remote);
        if (!((localTextChanged || localNonTextChanged) && (remoteTextChanged || remoteNonTextChanged)))
        {
            return false;
        }

        return localNonTextChanged
            || remoteNonTextChanged
            || local.IsTodoLike || baseline.IsTodoLike || remote.IsTodoLike
            || HasRecurrence(local) || HasRecurrence(baseline) || HasRecurrence(remote)
            || local.IsDeleted || baseline.IsDeleted || remote.IsDeleted;
    }

    private static bool SameTextFields(CalendarEvent left, CalendarEvent right) =>
        string.Equals(left.Title, right.Title, StringComparison.Ordinal)
        && string.Equals(left.Location, right.Location, StringComparison.Ordinal)
        && string.Equals(left.Description, right.Description, StringComparison.Ordinal);

    private static SyncEventSnapshot? CreateRemoteSnapshot(
        string localEventId, string accountBindingId, string calendarId, Event remote)
    {
        if (string.IsNullOrWhiteSpace(localEventId) || string.IsNullOrWhiteSpace(accountBindingId)
            || string.IsNullOrWhiteSpace(calendarId) || string.IsNullOrWhiteSpace(remote.Id)
            || string.IsNullOrWhiteSpace(remote.ETag)
            || string.Equals(remote.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new SyncEventSnapshot(localEventId, accountBindingId, calendarId, remote.Id, remote.ETag,
            2, JsonSerializer.Serialize(remote), DateTimeOffset.UtcNow.UtcTicks);
    }

    private async Task<SyncPlanExecution> ExecuteSyncPlanAsync(
        IGoogleCalendarClient client,
        string calendarId,
        string accountBindingId,
        string primaryCalendarId,
        SyncConflictPolicy conflictPolicy,
        IReadOnlyList<SyncPlanItem> plan,
        ICollection<SyncFailureDiagnostic> failures,
        IReadOnlyDictionary<string, IReadOnlyList<GoogleReminderOverride>> reminderDefaults,
        bool adoptEmailRemindersAsLocalNotifications,
        CancellationToken cancellationToken,
        IReadOnlySet<SyncConflictApprovalItem> approvedConflicts)
    {
        var pushed = 0;
        var pulled = 0;
        var skipped = 0;
        var conflicts = 0;
        var failed = 0;
        var deleted = 0;
        var recreated = 0;

        foreach (var item in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var executableItem = item;

            if (item.IsConflict && item.LocalEvent is { } conflictLocal && item.RemoteEvent is { } conflictRemote)
            {
                var mergeOutcome = await TryMergeTextConflictAsync(
                    client, calendarId, accountBindingId, conflictLocal, conflictRemote,
                    conflictPolicy, cancellationToken, failures: failures);
                if (mergeOutcome == TextMergeExecutionResult.SkippedUntrustedBaseline
                    && await IsPreviewApprovedConflictStillCurrentAsync(calendarId, item, approvedConflicts, cancellationToken))
                {
                    var approvalStillCurrent = true;
                    if (item.Action == SyncPlanAction.PullRemote)
                    {
                        try
                        {
                            var latestRemote = await client.GetEventAsync(calendarId, conflictRemote.Id!, cancellationToken);
                            approvalStillCurrent = string.Equals(latestRemote.ETag, conflictRemote.ETag, StringComparison.Ordinal);
                            if (approvalStillCurrent)
                            {
                                executableItem = item with { RemoteEvent = latestRemote };
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            failures.Add(CreatePullFailureDiagnostic(calendarId, conflictRemote.Id, null, ex,
                                "PreviewApprovalRevalidation", "競合承認後のGoogle予定の再確認に失敗しました。"));
                            failed++;
                            continue;
                        }
                    }

                    if (approvalStillCurrent)
                    {
                        // A confirmed preview authorizes this exact local revision
                        // and remote ETag only. New or changed conflicts remain held.
                        mergeOutcome = TextMergeExecutionResult.NotApplicable;
                    }
                }
                if (mergeOutcome == TextMergeExecutionResult.Applied)
                {
                    pushed++;
                    continue;
                }
                if (mergeOutcome is TextMergeExecutionResult.SkippedConflict
                    or TextMergeExecutionResult.SkippedLocalChanged
                    or TextMergeExecutionResult.SkippedUnsupportedFields
                    or TextMergeExecutionResult.SkippedUntrustedBaseline)
                {
                    skipped++;
                    conflicts++;
                    continue;
                }
                if (mergeOutcome == TextMergeExecutionResult.Failed)
                {
                    failed++;
                    conflicts++;
                    continue;
                }
            }

            if (item.RequiresTodoReminderCleanup && item.Action != SyncPlanAction.PushLocal)
            {
                var currentLocal = item.LocalEvent is { } plannedLocal
                    ? await _repository.FindEventByIdAsync(plannedLocal.Id)
                    : await _repository.FindEventByGoogleEventIdAsync(calendarId, item.RemoteEvent?.Id);
                var missingPlannedLocal = item.LocalEvent is not null && currentLocal is null;
                var invalidCurrentLocal = currentLocal is not null
                    && (!currentLocal.IsTodoLike
                        || currentLocal.IsDeleted
                        || !string.Equals(currentLocal.CalendarId, calendarId, StringComparison.Ordinal)
                        || !string.Equals(currentLocal.GoogleEventId, item.RemoteEvent?.Id, StringComparison.Ordinal));
                if (missingPlannedLocal || invalidCurrentLocal)
                {
                    executableItem = item with { RequiresTodoReminderCleanup = false };
                }

                if (executableItem.RequiresTodoReminderCleanup)
                {
                    try
                    {
                        var currentRemote = item.RemoteEvent!;
                        currentRemote.Reminders = TodoReminderPolicy.CreateGoogleRemindersDisabled();
                        var cleanedRemote = await UpdateEventAsync(
                            client, calendarId, currentRemote.Id, currentRemote, currentRemote.ETag, cancellationToken);
                        executableItem = item with { RemoteEvent = cleanedRemote };

                        if (item.Action == SyncPlanAction.SkipConflict && item.LocalEvent is { } skippedLocal)
                        {
                            await _repository.ApplyTodoReminderCleanupStateAsync(
                                skippedLocal.Id,
                                preserveDirtyState: true);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        var diagnostic = item.LocalEvent is { } localTodo
                            ? CreateFailureDiagnostic(localTodo, "TodoReminderCleanup", ex, "ToDoのGoogle通知削除に失敗しました。")
                                with { FailureCategory = "TodoReminderCleanup" }
                            : CreatePullFailureDiagnostic(calendarId, null, null, ex, "TodoReminderCleanup", "ToDoのGoogle通知削除に失敗しました。");
                        failures.Add(diagnostic);
                        failed++;
                        continue;
                    }
                }
            }

            switch (executableItem.Action)
            {
                case SyncPlanAction.SkipConflict:
                    skipped++;
                    conflicts++;
                    break;

                case SyncPlanAction.PullRemote:
                    try
                    {
                        var remoteEvent = executableItem.RemoteEvent!;
                        var mappedRemote = GoogleEventMapper.FromGoogleEvent(
                            remoteEvent,
                            calendarId,
                            GetDefaultReminders(reminderDefaults, calendarId),
                            adoptEmailRemindersAsLocalNotifications);
                        var remoteSnapshot = CreateRemoteSnapshot(
                            executableItem.LocalEvent?.Id ?? mappedRemote.Id, accountBindingId, calendarId, remoteEvent);
                        var applied = await _repository.TryUpsertSyncedEventAsync(mappedRemote, executableItem.LocalEvent, remoteSnapshot);
                        if (applied)
                        {
                            pulled++;
                        }
                        else
                        {
                            skipped++;
                            var currentPulledLocal = string.IsNullOrWhiteSpace(remoteEvent.Id)
                                ? null
                                : await _repository.FindEventByGoogleEventIdAsync(calendarId, remoteEvent.Id);
                            var remoteChangedSinceLastSync = currentPulledLocal is null
                                || string.IsNullOrWhiteSpace(currentPulledLocal.LastSyncedGoogleEtag)
                                || string.IsNullOrWhiteSpace(remoteEvent.ETag)
                                || !string.Equals(currentPulledLocal.LastSyncedGoogleEtag, remoteEvent.ETag, StringComparison.Ordinal);
                            if (executableItem.IsConflict || remoteChangedSinceLastSync)
                            {
                                conflicts++;
                            }
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failures.Add(CreatePullFailureDiagnostic(calendarId, null, null, ex, "PlanPull", ex.Message));
                        failed++;
                    }
                    break;

                case SyncPlanAction.PushLocal:
                    var localEvent = executableItem.LocalEvent!;
                    var currentLocal = await _repository.FindEventByIdAsync(localEvent.Id);
                    if (currentLocal is null
                        || !string.Equals(currentLocal.Id, localEvent.Id, StringComparison.Ordinal)
                        || !string.Equals(currentLocal.CalendarId, calendarId, StringComparison.Ordinal)
                        || !string.Equals(currentLocal.GoogleEventId, localEvent.GoogleEventId, StringComparison.Ordinal)
                        || currentLocal.UpdatedAt.UtcTicks != localEvent.UpdatedAt.UtcTicks)
                    {
                        skipped++;
                        if (executableItem.IsConflict)
                        {
                            conflicts++;
                        }
                        break;
                    }
                    if (localEvent.IsTodoLike)
                    {
                        var requiresLocalCleanup = TodoReminderPolicy.RequiresLocalCleanup(localEvent)
                            || executableItem.RequiresTodoReminderCleanup;
                        TodoReminderPolicy.NormalizeLocalFields(localEvent);
                        if (!localEvent.IsDeleted && requiresLocalCleanup)
                        {
                            localEvent.IsDirty = true;
                            localEvent.DirtyFields = EventDirtyFieldTracker.MergeFieldNames(localEvent.DirtyFields, "Reminder");
                            await _repository.ApplyTodoReminderCleanupStateAsync(
                                localEvent.Id,
                                preserveDirtyState: true);
                        }
                    }
                    var operation = GetPushOperation(localEvent);
                    var outcome = await TryPushEventAsync(localEvent, operation, failures, () => localEvent.IsRecurrenceException
                        ? PushRecurrenceExceptionAsync(client, calendarId, localEvent, cancellationToken, executableItem.RemoteEvent)
                        : PushNormalEventAsync(client, calendarId, localEvent, cancellationToken, executableItem.RemoteEvent,
                            accountBindingId, primaryCalendarId), _logger);
                    if (!outcome.Success)
                    {
                        failed++;
                        conflicts += outcome.IsConflict ? 1 : 0;
                        break;
                    }

                    pushed++;
                    deleted += outcome.Deleted ? 1 : 0;
                    recreated += outcome.Recreated ? 1 : 0;
                    break;

                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        return new SyncPlanExecution(pushed, pulled, skipped, conflicts, failed, deleted, recreated);
    }

    private async Task<RemoteDelta> LoadRemoteDeltaAsync(
        IGoogleCalendarClient client,
        string calendarId,
        string? syncToken,
        ICollection<SyncFailureDiagnostic> failures,
        CancellationToken cancellationToken,
        bool persistTokenReset = true)
    {
        var events = new List<Event>();
        string? pageToken = null;
        string? nextSyncToken = null;
        DateTimeOffset? fullSyncStart = null;
        try
        {
            do
            {
                var page = await client.ListEventsAsync(new GoogleEventListRequest(
                    calendarId,
                    syncToken,
                    pageToken,
                    fullSyncStart,
                    ShowDeleted: true,
                    SingleEvents: false,
                    MaxResults: 2500), cancellationToken);
                events.AddRange(page.Items);
                pageToken = page.NextPageToken;
                if (string.IsNullOrWhiteSpace(pageToken))
                {
                    nextSyncToken = page.NextSyncToken;
                }
            }
            while (!string.IsNullOrWhiteSpace(pageToken));

            return new RemoteDelta(
                events,
                nextSyncToken,
                true,
                string.IsNullOrWhiteSpace(syncToken) ? RemoteSyncMode.InitialFull : RemoteSyncMode.Incremental,
                fullSyncStart);
        }
        catch (GoogleApiException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.Gone && !string.IsNullOrWhiteSpace(syncToken))
        {
            failures.Add(CreatePullFailureDiagnostic(calendarId, syncToken, pageToken, ex, "SyncTokenExpired", "410 Gone: sync token was reset before retry."));
            if (persistTokenReset)
            {
                await _repository.SaveSyncTokenAsync(calendarId, null);
            }
            var recovery = await LoadRemoteDeltaAsync(client, calendarId, null, failures, cancellationToken, persistTokenReset);
            return recovery with { Mode = RemoteSyncMode.RecoveryFull };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failures.Add(CreatePullFailureDiagnostic(calendarId, syncToken, pageToken, ex, "Pull", ex.Message));
            return new RemoteDelta([], null, false, RemoteSyncMode.Incremental, null);
        }
    }

    private async Task<bool> IsPreviewApprovedConflictStillCurrentAsync(
        string calendarId,
        SyncPlanItem item,
        IReadOnlySet<SyncConflictApprovalItem> approvedConflicts,
        CancellationToken cancellationToken)
    {
        if (item.LocalEvent is not { } local
            || item.RemoteEvent is not { } remote
            || string.IsNullOrWhiteSpace(remote.Id)
            || string.IsNullOrWhiteSpace(remote.ETag))
        {
            return false;
        }

        var expected = new SyncConflictApprovalItem(
            calendarId, local.Id, remote.Id, remote.ETag, CreateLocalConflictFingerprint(local));
        if (!approvedConflicts.Contains(expected))
        {
            return false;
        }

        // Re-read immediately before allowing the configured policy to act. The
        // repository's subsequent compare-and-swap and Google If-Match checks
        // protect the remaining execution window.
        var currentLocal = await _repository.FindEventByIdAsync(local.Id);
        cancellationToken.ThrowIfCancellationRequested();
        return currentLocal is not null
            && string.Equals(currentLocal.CalendarId, calendarId, StringComparison.Ordinal)
            && string.Equals(currentLocal.GoogleEventId, remote.Id, StringComparison.Ordinal)
            && string.Equals(CreateLocalConflictFingerprint(currentLocal), expected.LocalFingerprint, StringComparison.Ordinal);
    }

    private static SyncConflictApprovalItem CreateConflictApprovalItem(string calendarId, CalendarEvent local, Event remote) => new(
        calendarId, local.Id, remote.Id ?? string.Empty, remote.ETag, CreateLocalConflictFingerprint(local));

    private static string CreateLocalConflictFingerprint(CalendarEvent item)
    {
        var snapshot = new
        {
            item.Id,
            item.CalendarId,
            item.GoogleEventId,
            item.LastSyncedGoogleEtag,
            UpdatedAtUtcTicks = item.UpdatedAt.UtcTicks,
            item.DirtyFields,
            item.Title,
            item.Description,
            item.Location,
            StartUtcTicks = item.Start.UtcTicks,
            StartOffsetTicks = item.Start.Offset.Ticks,
            EndUtcTicks = item.End.UtcTicks,
            EndOffsetTicks = item.End.Offset.Ticks,
            item.StartTimeZoneId,
            item.EndTimeZoneId,
            item.IsAllDay,
            item.ColorId,
            item.RecurrenceJson,
            item.IsDeleted,
            item.IsTodoLike,
            item.ReminderMinutesBeforeStart,
            AppReminders = item.AppReminderMinutesBeforeStart.Order().ToArray(),
            EmailReminders = item.GoogleEmailReminderMinutesBeforeStart.Order().ToArray(),
            item.RecurringEventId,
            item.RecurringParentId,
            item.OriginalStart,
            item.IsRecurrenceException
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snapshot))));
    }

    private async Task<ResolvedSyncPlan> ResolveSyncPlanAsync(
        IGoogleCalendarClient client, string calendarId, IReadOnlyList<CalendarEvent> dirtyEvents,
        string? syncToken, SyncConflictPolicy conflictPolicy, bool isPreview,
        ICollection<SyncFailureDiagnostic> failures, CancellationToken cancellationToken)
    {
        var actualDirtyEvents = dirtyEvents.Select(TodoReminderPolicy.CloneForSyncPlanning).ToArray();
        var todoCleanupCandidates = (await _repository.LoadTodoEventsAsync())
            .Where(item => item.CalendarId == calendarId && TodoReminderPolicy.RequiresLocalCleanup(item))
            .Select(TodoReminderPolicy.CloneForSyncPlanning)
            .ToArray();
        var remoteLookupCandidates = actualDirtyEvents
            .Concat(todoCleanupCandidates)
            .DistinctBy(item => item.Id)
            .ToArray();

        var delta = await LoadRemoteDeltaAsync(client, calendarId, syncToken, failures, cancellationToken, !isPreview);
        if (!delta.Success)
        {
            return new(delta, [], [], new HashSet<string>(), remoteLookupCandidates.Select(e => e.Id).ToHashSet(StringComparer.Ordinal));
        }
        var reservedCreateIds = await LoadReservedCreateIdsAsync(calendarId);
        delta = delta with
        {
            Events = delta.Events
                .Where(item => string.IsNullOrWhiteSpace(item.Id) || !reservedCreateIds.Contains(item.Id))
                .ToArray()
        };
        var lookup = await LoadRemoteEventsMissingFromFullSyncListAsync(client, calendarId, remoteLookupCandidates, delta, failures, cancellationToken);
        var cleanupLookup = delta.Mode == RemoteSyncMode.Incremental
            ? await LoadRemoteEventsForTodoCleanupAsync(client, calendarId, todoCleanupCandidates, delta.Events, failures, cancellationToken)
            : new RemoteDirtyLookupResult([], new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        var effective = delta.Events.Concat(lookup.Events).ToArray();
        effective = effective.Concat(cleanupLookup.Events).DistinctBy(item => item.Id).ToArray();
        var failedIds = lookup.FailedLocalIds.Concat(cleanupLookup.FailedLocalIds).ToHashSet(StringComparer.Ordinal);
        var notFoundIds = lookup.NotFoundLocalIds.Concat(cleanupLookup.NotFoundLocalIds).ToHashSet(StringComparer.Ordinal);
        var executable = actualDirtyEvents.Where(e => !failedIds.Contains(e.Id)).ToArray();
        var plan = AnnotateTodoReminderCleanup(
            BuildSyncPlan(executable, effective, conflictPolicy, delta.Mode),
            todoCleanupCandidates);
        return new(delta, effective, plan, notFoundIds, failedIds);
    }

    private async Task<HashSet<string>> LoadReservedCreateIdsAsync(string calendarId)
    {
        var operations = await _repository.LoadSyncCreateOperationsAsync();
        return operations
            .Where(operation => operation.State != SyncCreateOperationState.Confirmed
                && !string.Equals(operation.ReasonCode, "CancelledBeforeRequest", StringComparison.Ordinal)
                && (string.Equals(operation.CalendarId, calendarId, StringComparison.Ordinal)
                    || operation.CalendarId is null && string.Equals(operation.LocalCalendarId, calendarId, StringComparison.Ordinal)))
            .Select(operation => operation.RemoteEventId ?? operation.OperationId)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static Task<RemoteDirtyLookupResult> LoadRemoteEventsForTodoCleanupAsync(
        IGoogleCalendarClient client,
        string calendarId,
        IReadOnlyList<CalendarEvent> candidates,
        IReadOnlyList<Event> listedEvents,
        ICollection<SyncFailureDiagnostic> failures,
        CancellationToken cancellationToken)
    {
        var listedIds = listedEvents.Where(item => !string.IsNullOrWhiteSpace(item.Id))
            .Select(item => item.Id!).ToHashSet(StringComparer.Ordinal);
        var missing = candidates.Where(item => !string.IsNullOrWhiteSpace(item.GoogleEventId)
            && !listedIds.Contains(item.GoogleEventId!)).ToArray();
        return LoadRemoteEventsForDirtyAsync(client, calendarId, missing, failures, cancellationToken);
    }

    private static IReadOnlyList<SyncPlanItem> AnnotateTodoReminderCleanup(
        IReadOnlyList<SyncPlanItem> plan,
        IReadOnlyList<CalendarEvent> cleanupCandidates)
    {
        var candidates = cleanupCandidates
            .Where(item => !string.IsNullOrWhiteSpace(item.GoogleEventId))
            .ToDictionary(item => item.GoogleEventId!, StringComparer.Ordinal);
        return plan.Select(item =>
        {
            if (item.RemoteEvent is not { } remote
                || string.Equals(remote.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                || !TodoReminderPolicy.HasGoogleReminders(remote)
                || !GoogleEventMapper.FromGoogleEvent(remote, item.LocalEvent?.CalendarId ?? "").IsTodoLike)
            {
                return item;
            }

            candidates.TryGetValue(remote.Id ?? string.Empty, out var candidate);
            return item with
            {
                LocalEvent = item.LocalEvent ?? candidate,
                RequiresTodoReminderCleanup = true
            };
        }).ToArray();
    }

    private static async Task<RemoteDirtyLookupResult> LoadRemoteEventsMissingFromFullSyncListAsync(
        IGoogleCalendarClient client,
        string calendarId,
        IReadOnlyList<CalendarEvent> dirtyEvents,
        RemoteDelta delta,
        ICollection<SyncFailureDiagnostic> failures,
        CancellationToken cancellationToken)
    {
        if (delta.Mode is not (RemoteSyncMode.InitialFull or RemoteSyncMode.RecoveryFull)
            )
        {
            return new RemoteDirtyLookupResult([], new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        }

        var listedGoogleEventIds = delta.Events
            .Where(item => !string.IsNullOrWhiteSpace(item.Id))
            .Select(item => item.Id!)
            .ToHashSet(StringComparer.Ordinal);
        var missingFromList = dirtyEvents.Where(item =>
            !string.IsNullOrWhiteSpace(item.GoogleEventId)
            && !listedGoogleEventIds.Contains(item.GoogleEventId!));
        return await LoadRemoteEventsForDirtyAsync(client, calendarId, missingFromList.ToArray(), failures, cancellationToken);
    }

    private static async Task<RemoteDirtyLookupResult> LoadRemoteEventsForDirtyAsync(
        IGoogleCalendarClient client,
        string calendarId,
        IReadOnlyList<CalendarEvent> dirtyEvents,
        ICollection<SyncFailureDiagnostic> failures,
        CancellationToken cancellationToken)
    {
        var remoteEvents = new List<Event>();
        var notFoundLocalIds = new HashSet<string>(StringComparer.Ordinal);
        var failedLocalIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var localEvent in dirtyEvents.Where(item => !string.IsNullOrWhiteSpace(item.GoogleEventId)))
        {
            try
            {
                remoteEvents.Add(await client.GetEventAsync(calendarId, localEvent.GoogleEventId!, cancellationToken));
            }
            catch (Exception ex) when (ex is not OperationCanceledException && IsNotFound(ex))
            {
                notFoundLocalIds.Add(localEvent.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && !IsNotFound(ex))
            {
                failures.Add(CreateFailureDiagnostic(localEvent, "LoadRemoteForDirty", ex));
                failedLocalIds.Add(localEvent.Id);
            }
        }

        return new RemoteDirtyLookupResult(remoteEvents, notFoundLocalIds, failedLocalIds);
    }

    private async Task<SyncPullSummary> PullRemoteEventsAsync(
        IGoogleCalendarClient client,
        string calendarId,
        string accountBindingId,
        SyncConflictPolicy conflictPolicy,
        ICollection<SyncFailureDiagnostic> failures,
        IReadOnlyDictionary<string, IReadOnlyList<GoogleReminderOverride>> reminderDefaults,
        bool adoptEmailRemindersAsLocalNotifications,
        CancellationToken cancellationToken)
    {
        var syncToken = await _repository.GetSyncTokenAsync(calendarId);
        var pulled = 0;
        var skipped = 0;
        var conflicts = 0;
        var canAdvanceSyncToken = true;
        var reservedCreateIds = await LoadReservedCreateIdsAsync(calendarId);
        string? pageToken = null;

        try
        {
            do
            {
                var page = await client.ListEventsAsync(
                    new GoogleEventListRequest(
                        calendarId,
                        syncToken,
                        pageToken,
                        null,
                        ShowDeleted: true,
                        SingleEvents: false,
                        MaxResults: 2500),
                    cancellationToken);
                foreach (var googleEvent in page.Items)
                {
                    // Do not import an intent's stable ID as a second local row. The
                    // durable operation owns reconciliation and binding for this identity.
                    if (!string.IsNullOrWhiteSpace(googleEvent.Id) && reservedCreateIds.Contains(googleEvent.Id))
                    {
                        skipped++;
                        continue;
                    }

                    var localEvent = await _repository.FindEventByGoogleEventIdAsync(calendarId, googleEvent.Id);
                    if (!ShouldApplyRemoteChange(localEvent, conflictPolicy))
                    {
                        conflicts++;
                        skipped++;
                        canAdvanceSyncToken = false;
                        continue;
                    }

                    var mappedRemote = GoogleEventMapper.FromGoogleEvent(
                        googleEvent,
                        calendarId,
                        GetDefaultReminders(reminderDefaults, calendarId),
                        adoptEmailRemindersAsLocalNotifications);
                    var remoteSnapshot = CreateRemoteSnapshot(
                        localEvent?.Id ?? mappedRemote.Id, accountBindingId, calendarId, googleEvent);
                    var applied = await _repository.TryUpsertSyncedEventAsync(mappedRemote, localEvent, remoteSnapshot);
                    if (applied)
                    {
                        pulled++;
                    }
                    else
                    {
                        skipped++;
                        conflicts++;
                        canAdvanceSyncToken = false;
                    }
                }

                if (string.IsNullOrWhiteSpace(page.NextPageToken))
                {
                    if (canAdvanceSyncToken)
                    {
                        await _repository.SaveSyncTokenAsync(calendarId, page.NextSyncToken);
                    }
                    break;
                }

                pageToken = page.NextPageToken;
            }
            while (true);
        }
        catch (GoogleApiException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.Gone && !string.IsNullOrWhiteSpace(syncToken))
        {
            failures.Add(CreatePullFailureDiagnostic(calendarId, syncToken, pageToken, ex, "SyncTokenExpired", "410 Gone: sync token をリセットして再取得します。"));
            await _repository.SaveSyncTokenAsync(calendarId, null);
            var retry = await PullRemoteEventsAsync(client, calendarId, accountBindingId, conflictPolicy, failures,
                reminderDefaults, adoptEmailRemindersAsLocalNotifications, cancellationToken);
            return new SyncPullSummary(pulled + retry.Pulled, skipped + retry.Skipped, conflicts + retry.Conflicts, retry.Failed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failures.Add(CreatePullFailureDiagnostic(calendarId, syncToken, pageToken, ex, "Pull", ex.Message));
            return new SyncPullSummary(pulled, skipped, conflicts, 1);
        }

        return new SyncPullSummary(pulled, skipped, conflicts, 0);
    }

    private static bool MatchesOriginalStart(Event googleEvent, DateTimeOffset expected, bool isAllDay)
    {
        if (googleEvent.OriginalStartTime is null)
        {
            return false;
        }

        if (isAllDay && DateTime.TryParse(googleEvent.OriginalStartTime.Date, out var date))
        {
            return date.Date == expected.Date;
        }

        return googleEvent.OriginalStartTime.DateTimeDateTimeOffset?.UtcDateTime == expected.UtcDateTime;
    }

    private static EventDateTime ToEventDateTime(DateTimeOffset value, bool isAllDay)
    {
        if (isAllDay)
        {
            return new EventDateTime { Date = value.Date.ToString("yyyy-MM-dd") };
        }

        return new EventDateTime
        {
            DateTimeDateTimeOffset = value,
            TimeZone = GoogleCalendarTimeZone.LocalIanaId
        };
    }

    private async Task<CalendarEvent?> TryLoadRemoteForPreviewAsync(
        IGoogleCalendarClient client,
        string calendarId,
        CalendarEvent localEvent,
        IReadOnlyDictionary<string, IReadOnlyList<GoogleReminderOverride>> reminderDefaults,
        bool adoptEmailRemindersAsLocalNotifications,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(localEvent.GoogleEventId))
        {
            return null;
        }

        try
        {
            var googleEvent = await client.GetEventAsync(calendarId, localEvent.GoogleEventId, cancellationToken);
            return GoogleEventMapper.FromGoogleEvent(
                googleEvent,
                calendarId,
                GetDefaultReminders(reminderDefaults, calendarId),
                adoptEmailRemindersAsLocalNotifications);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Error details are recorded in sync diagnostics by the caller.
            return null;
        }
    }

    private static IReadOnlyList<SyncFieldDiff> BuildFieldDiffs(CalendarEvent localEvent, CalendarEvent googleEvent, string direction)
    {
        return
        [
            Diff("Title", "件名", localEvent.Title, googleEvent.Title, direction),
            Diff("Start", "開始", FormatDateTime(localEvent.Start, localEvent.IsAllDay), FormatDateTime(googleEvent.Start, googleEvent.IsAllDay), direction),
            Diff("End", "終了", FormatDateTime(localEvent.End, localEvent.IsAllDay), FormatDateTime(googleEvent.End, googleEvent.IsAllDay), direction),
            Diff("AllDay", "終日", localEvent.IsAllDay ? "ON" : "OFF", googleEvent.IsAllDay ? "ON" : "OFF", direction),
            Diff("Description", "内容", localEvent.Description ?? "", googleEvent.Description ?? "", direction),
            Diff("Location", "場所", localEvent.Location ?? "", googleEvent.Location ?? "", direction),
            Diff("Calendar", "カレンダー", localEvent.CalendarId, googleEvent.CalendarId, direction),
            Diff("Color", "色", localEvent.ColorId ?? "", googleEvent.ColorId ?? "", direction),
            Diff("Reminder", "通知", FormatReminderDiffValue(localEvent), FormatReminderDiffValue(googleEvent), direction),
            Diff("Deleted", "削除", localEvent.IsDeleted ? "削除" : "通常", googleEvent.IsDeleted ? "削除" : "通常", direction)
        ];
    }

    private static SyncFieldDiff Diff(string fieldName, string displayName, string localValue, string googleValue, string direction)
    {
        return new SyncFieldDiff(
            fieldName,
            displayName,
            localValue,
            googleValue,
            direction,
            !string.Equals(localValue, googleValue, StringComparison.Ordinal));
    }

    private static string FormatDateTime(DateTimeOffset value, bool isAllDay)
    {
        return isAllDay ? value.ToString("yyyy/MM/dd") : value.ToString("yyyy/MM/dd HH:mm");
    }

    private static string FormatReminderDiffValue(CalendarEvent calendarEvent)
    {
        var parts = new List<string>();
        foreach (var minutes in calendarEvent.EffectiveAppReminderMinutesBeforeStart)
        {
            parts.Add($"popup {minutes}");
        }

        foreach (var minutes in calendarEvent.EffectiveGoogleEmailReminderMinutesBeforeStart)
        {
            parts.Add($"email {minutes}");
        }

        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }

    private static SyncPreviewItem ToPreviewItem(string calendarId, CalendarEvent calendarEvent, string kind, string detail, IReadOnlyList<SyncFieldDiff>? fieldDiffs = null)
    {
        return new SyncPreviewItem(
            calendarId,
            calendarEvent.Id,
            calendarEvent.GoogleEventId,
            string.IsNullOrWhiteSpace(calendarEvent.Title) ? "(no title)" : calendarEvent.Title,
            calendarEvent.Start,
            kind,
            detail,
            calendarEvent.DirtyFields,
            fieldDiffs ?? []);
    }

    private static SyncPreviewItem CreateCalendarPreviewFailure(
        string calendarId, IReadOnlyList<SyncFailureDiagnostic> failures)
    {
        var failure = failures.LastOrDefault();
        var guidance = failure is null
            ? GoogleSyncFailureClassifier.Classify(null, "RemoteList")
            : new GoogleSyncFailureGuidance(failure.FailureCategory ?? "UnknownRemoteFailure", failure.FailureReason,
                failure.FailureCategory is "RateLimited" or "TransientRemoteFailure");
        var metadata = failure is null
            ? $"分類: {guidance.Category} / {guidance.Message}"
            : $"分類: {guidance.Category} / HTTP: {failure.HttpStatusCode ?? "不明"} / {guidance.Message}";
        return new SyncPreviewItem(calendarId, null, null, "Google予定を取得できませんでした", null, "error",
            $"このカレンダーの同期プレビューを作成できませんでした。ローカル予定は変更されていません。{metadata}");
    }

    private static SyncPreviewItem CreateDirtyLookupPreviewFailure(
        string calendarId, CalendarEvent localEvent, SyncFailureDiagnostic? failure)
    {
        var guidance = failure is null
            ? GoogleSyncFailureClassifier.Classify(null, "RemoteDirtyLookup")
            : new GoogleSyncFailureGuidance(failure.FailureCategory ?? "UnknownRemoteFailure", failure.FailureReason,
                failure.FailureCategory is "RateLimited" or "TransientRemoteFailure");
        var metadata = $"分類: {failure?.FailureCategory ?? failure?.Operation ?? "RemoteDirtyLookup"}"
            + $" / HTTP: {failure?.HttpStatusCode ?? "不明"} / {guidance.Message}";
        return ToPreviewItem(calendarId, localEvent, "error",
            $"Google側予定の確認に失敗したため、この予定は今回の同期対象から除外されます。{metadata}");
    }

    private static SyncDirtyItem ToDirtyItem(CalendarEvent calendarEvent, SyncFailureDiagnostic? failure, SyncCreateOperation? createOperation)
    {
        return new SyncDirtyItem(
            calendarEvent.Id,
            calendarEvent.IsTodoLike ? "ToDo" : "予定",
            calendarEvent.CalendarId,
            calendarEvent.Start,
            string.IsNullOrWhiteSpace(calendarEvent.Title) ? "(no title)" : calendarEvent.Title,
            GetPushOperation(calendarEvent),
            calendarEvent.GoogleEventId,
            calendarEvent.UpdatedAt,
            failure?.FailureReason,
            null,
            calendarEvent.DirtyFields,
            createOperation?.State.ToString(),
            createOperation?.Diagnostic ?? createOperation?.ReasonCode,
            createOperation?.RemoteEventId ?? (createOperation is null ? null : createOperation.OperationId));
    }

    private static string GetPushOperation(CalendarEvent calendarEvent)
    {
        if (calendarEvent.IsDeleted)
        {
            return "削除";
        }

        return string.IsNullOrWhiteSpace(calendarEvent.GoogleEventId) ? "作成" : "更新";
    }

    private static SyncFailureDiagnostic CreateFailureDiagnostic(
        CalendarEvent calendarEvent,
        string operation,
        Exception? exception,
        string? reason = null)
    {
        var googleException = exception as GoogleApiException;
        var guidance = GoogleSyncFailureClassifier.Classify(exception, operation);
        return new SyncFailureDiagnostic(
            DateTimeOffset.Now,
            string.IsNullOrWhiteSpace(calendarEvent.Title) ? "(no title)" : calendarEvent.Title,
            calendarEvent.Start,
            calendarEvent.CalendarId,
            calendarEvent.Id,
            calendarEvent.GoogleEventId,
            operation,
            calendarEvent.IsTodoLike ? "ToDo" : "予定",
            reason ?? guidance.Message,
            googleException?.HttpStatusCode.ToString(),
            null,
            null,
            FailureCategory: guidance.Category);
    }

    private async Task<CalendarEvent[]> GetUnlinkedDirtyNormalEventsAsync(
        IEnumerable<CalendarEvent> events,
        string? calendarId = null)
    {
        var candidates = events
            .Where(item => string.IsNullOrWhiteSpace(calendarId)
                || string.Equals(item.CalendarId, calendarId, StringComparison.Ordinal))
            .Where(item => item.IsDirty
                && !item.IsDeleted
                && !item.IsRecurrenceException
                && string.IsNullOrWhiteSpace(item.GoogleEventId))
            .ToArray();
        if (candidates.Length == 0)
        {
            return [];
        }

        var operationCounts = (await _repository.LoadSyncCreateOperationsAsync())
            .Where(item => item.State != SyncCreateOperationState.Confirmed)
            .GroupBy(item => item.LocalEventId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return candidates
            .Where(item => !operationCounts.TryGetValue(item.Id, out var count) || count != 1)
            .ToArray();
    }

    private async Task<bool> RecoverUncertainCreatesBeforePullAsync(
        IGoogleCalendarClient client,
        string requestedCalendarId,
        string accountBindingId,
        string primaryCalendarId,
        IReadOnlyList<CalendarEvent> localEvents,
        ICollection<SyncFailureDiagnostic> failures,
        CancellationToken cancellationToken)
    {
        var canonicalCalendarId = string.Equals(requestedCalendarId, GoogleCalendarDefaults.PrimaryCalendarId, StringComparison.Ordinal)
            ? primaryCalendarId
            : requestedCalendarId;
        var equivalentCalendarIds = string.Equals(requestedCalendarId, GoogleCalendarDefaults.PrimaryCalendarId, StringComparison.Ordinal)
            || string.Equals(requestedCalendarId, primaryCalendarId, StringComparison.Ordinal)
            ? new[] { GoogleCalendarDefaults.PrimaryCalendarId, primaryCalendarId }.ToHashSet(StringComparer.Ordinal)
            : new[] { requestedCalendarId }.ToHashSet(StringComparer.Ordinal);
        var operations = (await _repository.LoadSyncCreateOperationsAsync())
            .Where(item => (item.CalendarId is not null && equivalentCalendarIds.Contains(item.CalendarId))
                || (item.CalendarId is null && equivalentCalendarIds.Contains(item.LocalCalendarId ?? string.Empty)))
            .Where(item => item.State is SyncCreateOperationState.InFlight or SyncCreateOperationState.OutcomeUnknown
                or SyncCreateOperationState.Held or SyncCreateOperationState.Orphaned)
            .Where(item => !string.Equals(item.ReasonCode, "CancelledBeforeRequest", StringComparison.Ordinal))
            .GroupBy(item => item.LocalEventId, StringComparer.Ordinal)
            .ToArray();
        foreach (var group in operations)
        {
            if (group.Count() != 1)
            {
                failures.Add(CreateOperationRecoveryDiagnostic(requestedCalendarId, group.Key,
                    "複数の新規同期intentが同じローカル予定を参照するため、カレンダー同期を保留しました。"));
                return false;
            }

            var operation = group.Single();
            if (operation.State is SyncCreateOperationState.Held or SyncCreateOperationState.Orphaned)
            {
                failures.Add(CreateOperationRecoveryDiagnostic(requestedCalendarId, group.Key,
                    operation.Diagnostic ?? "復元・移動・削除の影響で状態が不明な新規同期intentが残るため、このカレンダーを保留しました。"));
                return false;
            }

            if (!string.Equals(operation.AccountBindingId, accountBindingId, StringComparison.Ordinal)
                || !equivalentCalendarIds.Contains(operation.CalendarId ?? string.Empty)
                || !string.Equals(operation.RemoteEventId, operation.OperationId, StringComparison.Ordinal))
            {
                failures.Add(CreateOperationRecoveryDiagnostic(requestedCalendarId, group.Key,
                    "新規同期intentのアカウント・カレンダー・安定IDが現在の同期先と一致しないため保留しました。"));
                return false;
            }

            try
            {
                var remote = await client.GetEventAsync(operation.CalendarId!, operation.RemoteEventId!, cancellationToken);
                ValidateCreateResponse(remote, operation);
                await CompleteCreateAsync(operation, remote);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures.Add(CreateOperationRecoveryDiagnostic(requestedCalendarId, group.Key,
                    exception is GoogleApiException { HttpStatusCode: System.Net.HttpStatusCode.NotFound }
                        ? "送信結果不明の予定が安定IDで見つかりません。重複防止のため再登録せず、対象カレンダーの同期を保留しました。"
                        : "送信結果不明の予定を安定IDとmarkerで照合できません。重複防止のため対象カレンダーを保留しました。"));
                return false;
            }
        }

        return true;
    }

    private static SyncFailureDiagnostic CreateOperationRecoveryDiagnostic(string calendarId, string localEventId, string reason) =>
        new(DateTimeOffset.UtcNow, "(予定内容は診断に記録しません)", DateTimeOffset.UtcNow, calendarId, localEventId,
            null, "新規予定の復旧", "CreateRecovery", reason, null, null, null,
            Direction: "Push", FailureCategory: "CreateRecovery");

    private async Task<bool> EnsureCalendarIdentityUniqueAsync(
        string requestedCalendarId,
        string primaryCalendarId,
        ICollection<SyncFailureDiagnostic> failures)
    {
        var isPrimary = string.Equals(requestedCalendarId, GoogleCalendarDefaults.PrimaryCalendarId, StringComparison.Ordinal)
            || string.Equals(requestedCalendarId, primaryCalendarId, StringComparison.Ordinal);
        var canonicalCalendarId = isPrimary ? primaryCalendarId : requestedCalendarId;
        var identities = isPrimary
            ? new[] { GoogleCalendarDefaults.PrimaryCalendarId, primaryCalendarId }.Distinct(StringComparer.Ordinal).ToArray()
            : [requestedCalendarId];
        var duplicateIds = await _repository.LoadDuplicateGoogleEventIdsAsync(identities);
        if (duplicateIds.Count == 0)
        {
            var identitySet = identities.ToHashSet(StringComparer.Ordinal);
            var duplicateOperations = (await _repository.LoadSyncCreateOperationsAsync())
                .Where(item => item.CalendarId is not null && identitySet.Contains(item.CalendarId)
                    && !string.IsNullOrWhiteSpace(item.RemoteEventId))
                .GroupBy(item => item.RemoteEventId, StringComparer.Ordinal)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicateOperations is null)
            {
                return true;
            }

            failures.Add(CreateOperationRecoveryDiagnostic(requestedCalendarId, duplicateOperations.First().LocalEventId,
                "複数の操作intentが同じGoogle予定IDを参照するため、このカレンダーを保留しました。"));
            return false;
        }

        failures.Add(new SyncFailureDiagnostic(DateTimeOffset.UtcNow, "(予定内容は診断に記録しません)", DateTimeOffset.UtcNow,
            requestedCalendarId, string.Empty, null, "重複Google予定ID", "DataIntegrity",
            $"同一カレンダー内でGoogle予定IDが重複するローカル行を {duplicateIds.Count} 組検出しました。誤った紐付けを防ぐため、このカレンダーの同期を保留しました。",
            null, null, null, Direction: "Pull", FailureCategory: "DuplicateGoogleEventId"));
        return false;
    }

    private static IEnumerable<SyncFailureDiagnostic> CreateAmbiguousCreateDiagnostics(
        string calendarId,
        IReadOnlyList<CalendarEvent> events)
    {
        const string reason = "Google Event IDのない未同期予定は、新規予定か登録成功後に応答を失った既存予定か判別できません。予定とsync tokenを保持し、このカレンダーの同期を停止しました。Google側で登録状態を確認してから解決してください。";
        return events.Select(item => new SyncFailureDiagnostic(
            DateTimeOffset.UtcNow,
            "(予定内容は診断に記録しません)",
            item.Start,
            calendarId,
            item.Id,
            null,
            "新規登録確認",
            item.IsTodoLike ? "ToDo" : "予定",
            reason,
            null,
            null,
            null,
            Direction: "Push",
            FailureCategory: "AmbiguousCreate"));
    }

    private static SyncFailureDiagnostic CreatePullFailureDiagnostic(
        string calendarId,
        string? syncToken,
        string? pageToken,
        Exception exception,
        string category,
        string reason)
    {
        var googleException = exception as GoogleApiException;
        var guidance = GoogleSyncFailureClassifier.Classify(exception, category);
        var isUntrustedExceptionText = string.Equals(reason, exception.Message, StringComparison.Ordinal);
        return new SyncFailureDiagnostic(
            DateTimeOffset.Now,
            "(pull)",
            DateTimeOffset.Now,
            calendarId,
            "",
            null,
            "取得",
            "Remote",
            isUntrustedExceptionText || googleException is not null ? guidance.Message : reason,
            googleException?.HttpStatusCode.ToString(),
            null,
            null,
            "Pull",
            !string.IsNullOrWhiteSpace(syncToken),
            pageToken,
            guidance.Category);
    }

    private static SyncDirtyItem ToDirtyItem(CalendarEvent calendarEvent)
    {
        return new SyncDirtyItem(
            calendarEvent.IsTodoLike ? "ToDo" : "予定",
            calendarEvent.CalendarId,
            calendarEvent.Start,
            string.IsNullOrWhiteSpace(calendarEvent.Title) ? "(no title)" : calendarEvent.Title,
            calendarEvent.IsDeleted ? "削除" : string.IsNullOrWhiteSpace(calendarEvent.GoogleEventId) ? "作成" : "更新",
            calendarEvent.GoogleEventId,
            calendarEvent.UpdatedAt);
    }

    private async Task SaveSyncResultAsync(SyncResult result, bool keepHistory)
    {
        await _repository.SaveSettingValueAsync(SyncLastResultKey, JsonSerializer.Serialize(result));
        if (!keepHistory)
        {
            return;
        }

        var history = (await LoadStoredSyncHistoryAsync()).ToList();
        history.Insert(0, result);
        await _repository.SaveSettingValueAsync(SyncHistoryKey, JsonSerializer.Serialize(history.Take(MaxSyncHistoryCount)));
    }

    private async Task<IReadOnlyList<SyncResult>> LoadSyncHistoryAsync()
    {
        var lastJson = await _repository.LoadSettingValueAsync(SyncLastResultKey);
        var history = (await LoadStoredSyncHistoryAsync()).ToList();
        var last = DeserializeSyncResult(lastJson);
        if (last is not null && history.All(item => item.StartedAt != last.StartedAt))
        {
            history.Insert(0, last);
        }

        return history
            .OrderByDescending(item => item.StartedAt)
            .Take(MaxSyncHistoryCount)
            .Select(SanitizePersistedSyncResult)
            .ToArray();
    }

    private async Task<IReadOnlyList<SyncResult>> LoadStoredSyncHistoryAsync()
    {
        return DeserializeSyncResults(await _repository.LoadSettingValueAsync(SyncHistoryKey));
    }

    private async Task SaveFailureDiagnosticsAsync(IReadOnlyCollection<SyncFailureDiagnostic> failures)
    {
        await _repository.SaveSettingValueAsync(
            SyncLastFailuresKey,
            failures.Count == 0 ? null : JsonSerializer.Serialize(failures));
    }

    private async Task SaveFailureDiagnosticsAsync(
        IReadOnlyCollection<SyncFailureDiagnostic> failures,
        IReadOnlySet<string> attemptedLocalIds)
    {
        var attemptedIds = attemptedLocalIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        if (attemptedIds.Count == 0)
        {
            await SaveFailureDiagnosticsAsync(failures);
            return;
        }

        var dirtyIds = (await _repository.LoadDirtyEventsAsync())
            .Select(item => item.Id)
            .ToHashSet(StringComparer.Ordinal);
        var existing = await LoadFailureDiagnosticsAsync();
        var merged = existing
            .Where(failure => string.IsNullOrWhiteSpace(failure.LocalId)
                || !attemptedIds.Contains(failure.LocalId) && dirtyIds.Contains(failure.LocalId))
            .Concat(failures)
            .ToArray();

        await SaveFailureDiagnosticsAsync(merged);
    }

    private async Task SavePullFailureDiagnosticsAsync(
        IReadOnlyCollection<SyncFailureDiagnostic> failures,
        IReadOnlyCollection<string> attemptedCalendarIds)
    {
        var attemptedCalendars = attemptedCalendarIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        if (attemptedCalendars.Count == 0)
        {
            await SaveFailureDiagnosticsAsync(failures);
            return;
        }

        var dirtyIds = (await _repository.LoadDirtyEventsAsync())
            .Select(item => item.Id)
            .ToHashSet(StringComparer.Ordinal);
        var existing = await LoadFailureDiagnosticsAsync();
        var merged = existing
            .Where(failure => !string.IsNullOrWhiteSpace(failure.LocalId)
                ? dirtyIds.Contains(failure.LocalId)
                : !attemptedCalendars.Contains(failure.CalendarId))
            .Concat(failures)
            .ToArray();

        await SaveFailureDiagnosticsAsync(merged);
    }

    private async Task<IReadOnlyList<SyncFailureDiagnostic>> LoadFailureDiagnosticsAsync()
    {
        var json = await _repository.LoadSettingValueAsync(SyncLastFailuresKey);
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return (JsonSerializer.Deserialize<List<SyncFailureDiagnostic?>>(json) ?? [])
                .OfType<SyncFailureDiagnostic>()
                .Select(SanitizePersistedFailureDiagnostic)
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IReadOnlyList<SyncResult> DeserializeSyncResults(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return (JsonSerializer.Deserialize<List<SyncResult?>>(json) ?? [])
                .OfType<SyncResult>()
                .Select(SanitizePersistedSyncResult)
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static SyncResult? DeserializeSyncResult(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var result = JsonSerializer.Deserialize<SyncResult>(json);
            return result is null ? null : SanitizePersistedSyncResult(result);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static SyncResult SanitizePersistedSyncResult(SyncResult result)
    {
        // Older versions persisted raw exception text in Message. Keep the numeric outcome while
        // replacing the entire free-form field with a deterministic summary.
        var message = result.Failed > 0 || result.Conflicts > 0
            ? $"同期結果: {result.SummaryText}。診断の詳細を確認してください。"
            : $"同期結果: {result.SummaryText}。";
        return result with { Message = message };
    }

    private static SyncFailureDiagnostic SanitizePersistedFailureDiagnostic(SyncFailureDiagnostic failure)
    {
        var guidance = GoogleSyncFailureClassifier.ClassifyPersisted(failure.FailureCategory);
        const string sanitizedTitle = "(予定内容は診断に記録しません)";
        var status = int.TryParse(failure.HttpStatusCode, out var statusCode) && statusCode is >= 100 and <= 599
            ? statusCode.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : Enum.TryParse<System.Net.HttpStatusCode>(failure.HttpStatusCode, ignoreCase: false, out var parsedStatus)
                && (int)parsedStatus is >= 100 and <= 599
                    ? parsedStatus.ToString()
                    : null;
        return failure with
        {
            Title = sanitizedTitle,
            FailureReason = guidance.Message,
            HttpStatusCode = status,
            GoogleErrorMessage = null,
            ExceptionMessage = null,
            PageToken = null,
            FailureCategory = guidance.Category
        };
    }
}

public enum GoogleNotFoundSyncAction
{
    MarkLocalSynced,
    RecreateRemote,
    HoldForResolution
}

internal sealed record SyncPushSummary(int Pushed, int Failed, int Conflicts, int Deleted, int Recreated);
internal sealed record SyncPullSummary(int Pulled, int Skipped, int Conflicts, int Failed);
internal enum SyncPlanAction
{
    PushLocal,
    PullRemote,
    SkipConflict
}

internal enum RemoteSyncMode
{
    InitialFull,
    Incremental,
    RecoveryFull
}

internal sealed record SyncPlanItem(
    SyncPlanAction Action,
    CalendarEvent? LocalEvent,
    Event? RemoteEvent,
    bool IsConflict,
    bool RequiresTodoReminderCleanup = false);

internal sealed record SyncPlanExecution(
    int Pushed,
    int Pulled,
    int Skipped,
    int Conflicts,
    int Failed,
    int Deleted,
    int Recreated);

internal enum TextMergeExecutionResult
{
    NotApplicable,
    Applied,
    SkippedConflict,
    SkippedLocalChanged,
    SkippedUnsupportedFields,
    SkippedUntrustedBaseline,
    Failed
}

internal sealed record RemoteDirtyLookupResult(IReadOnlyList<Event> Events, IReadOnlySet<string> NotFoundLocalIds, IReadOnlySet<string> FailedLocalIds);

internal sealed record ResolvedSyncPlan(RemoteDelta Delta, IReadOnlyList<Event> EffectiveRemoteEvents,
    IReadOnlyList<SyncPlanItem> Plan, IReadOnlySet<string> NotFoundLocalIds, IReadOnlySet<string> FailedLocalIds);

internal sealed record RemoteDelta(
    IReadOnlyList<Event> Events,
    string? NextSyncToken,
    bool Success,
    RemoteSyncMode Mode,
    DateTimeOffset? FullSyncStart);

public sealed record GoogleReminderRefreshResult(int UpdatedExisting, int UpsertedMissing, int Skipped)
{
    public int TotalAffected => UpdatedExisting + UpsertedMissing;
}

internal sealed record SyncPushOutcome(bool Success, bool Deleted, bool Recreated, bool IsConflict = false)
{
    public static SyncPushOutcome Pushed { get; } = new(true, false, false);
    public static SyncPushOutcome Failed { get; } = new(false, false, false);
    public static SyncPushOutcome PreconditionConflict { get; } = new(false, false, false, true);
    public static SyncPushOutcome DeletedEvent { get; } = new(true, true, false);
    public static SyncPushOutcome RecreatedEvent { get; } = new(true, false, true);
}
