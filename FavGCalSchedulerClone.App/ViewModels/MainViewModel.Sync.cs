using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FavGCalSchedulerClone.App.Commands;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Win32;

namespace FavGCalSchedulerClone.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly SemaphoreSlim _syncDataOperationGate = new(1, 1);
    private int _manualSyncFlowInProgress;
    private int _shutdownRequested;

    public async Task StopAndDrainForShutdownAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Exchange(ref _shutdownRequested, 1);
        JapaneseHolidayService.HolidaysChanged -= JapaneseHolidayService_HolidaysChanged;
        CancelPendingSearch();
        await DrainCalendarBackgroundWorkAsync(cancellationToken);
        await _quickSearchOperations.StopAsync(cancellationToken);
        _quickSearchOperations.Dispose();

        await _syncDataOperationGate.WaitAsync(cancellationToken);
        try
        {
            await _settingsPersistenceGate.WaitAsync(cancellationToken);
            _settingsPersistenceGate.Release();
        }
        finally
        {
            _syncDataOperationGate.Release();
        }
    }

    public Task<SyncPreview> CreateSyncPreviewAsync() =>
        RunExclusiveSyncDataOperationAsync(CreateSyncPreviewCoreAsync);

    private async Task<SyncPreview> CreateSyncPreviewCoreAsync()
    {
        await SaveOAuthPathAsync();
        if (!await EnsureGoogleCalendarBindingAsync(allowUserConfirmation: true))
        {
            throw new OperationCanceledException("Googleアカウントの確認がキャンセルされました。");
        }
        await EnsureGoogleIdentityIntegrityAsync();
        return await _syncService.PreviewAsync(CreateSettingsSnapshot());
    }

    public async Task<SyncResult?> SynchronizeManuallyAsync()
    {
        SyncPostCompletionWarningText = string.Empty;
        return await SynchronizeAsync(reportErrors: true, SyncInvocationKind.Manual);
    }

    public void SetManualSyncPreviewConfirmation(Func<SyncPreview, Task<bool>>? confirmManualSyncPreviewAsync)
    {
        _confirmManualSyncPreviewAsync = confirmManualSyncPreviewAsync;
    }

    public void SetGoogleCalendarBindingConfirmation(Func<GoogleCalendarInfo, Task<bool>>? confirmGoogleCalendarBindingAsync)
    {
        _confirmGoogleCalendarBindingAsync = confirmGoogleCalendarBindingAsync;
    }

    public void SetLegacyCreateConfirmation(Func<CalendarEvent, Task<bool>>? confirmLegacyCreateAsync)
    {
        _confirmLegacyCreateAsync = confirmLegacyCreateAsync;
    }

    public Task<SyncResult> ResolveAmbiguousCreateAsNewAsync(string localEventId) =>
        RunExclusiveSyncDataOperationAsync(() => ResolveAmbiguousCreateAsNewCoreAsync(localEventId));

    private async Task<SyncResult> ResolveAmbiguousCreateAsNewCoreAsync(string localEventId)
    {
        await SaveOAuthPathAsync();
        if (!await EnsureGoogleCalendarBindingAsync(allowUserConfirmation: true))
        {
            return SyncResult.Empty("Googleアカウントの確認がキャンセルされました。");
        }

        var calendarEvent = await _repository.FindEventByIdAsync(localEventId);
        if (calendarEvent is null || !calendarEvent.IsDirty || calendarEvent.IsDeleted
            || calendarEvent.IsRecurrenceException || !string.IsNullOrWhiteSpace(calendarEvent.GoogleEventId))
        {
            return SyncResult.Empty("対象予定は旧新規登録確認の条件を満たさないため変更していません。");
        }

        var existingOperations = await _repository.LoadSyncCreateOperationsAsync(localEventId);
        if (existingOperations.Count != 0)
        {
            return SyncResult.Empty("対象予定には既に同期intentがあります。新規登録intentは追加していません。");
        }

        if (_confirmLegacyCreateAsync is null || !await _confirmLegacyCreateAsync(calendarEvent))
        {
            return SyncResult.Empty("Google側に同じ予定が登録されていないことの確認をキャンセルしました。ローカル予定は保持しています。");
        }

        var payload = JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(calendarEvent));
        var operation = SyncCreateOperation.CreatePending(calendarEvent, payload);
        await _repository.SaveLegacyEventWithCreateOperationAsync(calendarEvent, operation);
        Status = "新規登録intentを記録しました。安定IDを使って同期します。";
        return await ResyncDirtyItemsCoreAsync([localEventId]);
    }

    public Task<bool> ConfirmGoogleCalendarBindingAsync() =>
        RunExclusiveSyncDataOperationAsync(() => EnsureGoogleCalendarBindingAsync(allowUserConfirmation: true));

    private async Task<bool> EnsureGoogleCalendarBindingAsync(bool allowUserConfirmation)
    {
        var settings = CreateSettingsSnapshot();
        if (string.IsNullOrWhiteSpace(settings.OAuthClientJsonPath) || !File.Exists(settings.OAuthClientJsonPath))
        {
            throw new InvalidOperationException("Googleアカウントを確認するにはOAuth client JSONを設定してください。");
        }

        var candidate = await _syncService.GetPrimaryCalendarCandidateAsync(settings.OAuthClientJsonPath);
        var existing = settings.GoogleCalendarSyncBinding;
        if (existing is not null)
        {
            if (!string.Equals(existing.PrimaryCalendarId, candidate.Id, StringComparison.Ordinal))
            {
                Status = "確認済みのGoogleアカウントと異なります。このデータベースからの同期を停止しました。別アカウントへの移行は専用のデータ移行手順が必要です。";
                throw new GoogleCalendarBindingException(GoogleCalendarBindingIssue.Mismatch, candidate);
            }

            var clientIdentityChanged = !string.Equals(existing.OAuthClientId, candidate.OAuthClientId, StringComparison.Ordinal);
            if (!existing.RequiresConfirmation && !clientIdentityChanged)
            {
                return true;
            }
        }

        if (!allowUserConfirmation || _confirmGoogleCalendarBindingAsync is null)
        {
            Status = "このデータベースとGoogleアカウントの対応確認が必要です。手動同期を実行して確認してください。";
            return false;
        }

        if (!await _confirmGoogleCalendarBindingAsync(candidate))
        {
            Status = "Googleアカウントの確認をキャンセルしました。ローカルデータは変更していません。";
            return false;
        }

        SettingsPersistenceRequest snapshot;
        AppSettings previous;
        lock (_settingsStateLock)
        {
            previous = CreateSettingsPersistenceSnapshotUnsafe();
            _settings.GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(
                existing?.BindingId is { } oldId && Guid.TryParseExact(oldId, "N", out _) ? oldId : Guid.NewGuid().ToString("N"),
                candidate.Id,
                DateTimeOffset.UtcNow,
                RequiresConfirmation: false)
            {
                OAuthClientId = candidate.OAuthClientId
            };
            snapshot = CreateSettingsPersistenceRequestUnsafe();
        }

        try
        {
            await PersistSettingsAsync(snapshot);
            Status = "Googleアカウントをこのデータベースに紐付けました。既存の未同期予定は別途確認が必要です。";
            return true;
        }
        catch
        {
            lock (_settingsStateLock)
            {
                if (_settingsRevision == snapshot.Revision)
                {
                    _settings = previous;
                }
            }
            throw;
        }
    }

    public async Task<SyncResult?> SynchronizeManuallyWithPreviewAsync()
    {
        if (Interlocked.Exchange(ref _manualSyncFlowInProgress, 1) != 0)
        {
            Status = "手動同期の確認または実行中です。";
            return null;
        }

        SyncPostCompletionWarningText = string.Empty;

        try
        {
            if (!await RunExclusiveSyncDataOperationAsync(() => EnsureGoogleCalendarBindingAsync(allowUserConfirmation: true)))
            {
                return null;
            }

            var settings = CreateSettingsSnapshot();
            SyncPreviewApproval? previewApproval = null;
            if (settings.ShowSyncPreviewBeforeManualSync && _confirmManualSyncPreviewAsync is not null)
            {
                var preview = await CreateSyncPreviewAsync();
                if (!await _confirmManualSyncPreviewAsync(preview))
                {
                    Status = "同期をキャンセルしました。";
                    return null;
                }
                previewApproval = preview.CreateApproval();
            }

            return await SynchronizeAsync(
                reportErrors: true,
                SyncInvocationKind.Manual,
                previewApproval: previewApproval);
        }
        finally
        {
            Interlocked.Exchange(ref _manualSyncFlowInProgress, 0);
        }
    }

    public Task<SyncResult> SynchronizeDirtyOnlyAsync() =>
        RunExclusiveSyncDataOperationAsync(SynchronizeDirtyOnlyCoreAsync);

    private async Task<SyncResult> SynchronizeDirtyOnlyCoreAsync()
    {
        if (!await EnsureGoogleCalendarBindingAsync(allowUserConfirmation: true))
        {
            return SyncResult.Empty("Googleアカウントの確認がキャンセルされました。");
        }
        var dirtyIds = (await _repository.LoadDirtyEventsAsync())
            .Select(item => item.Id)
            .ToArray();
        if (dirtyIds.Length == 0)
        {
            var empty = SyncResult.Empty("未同期の予定はありません。");
            Status = empty.Message;
            await RefreshOperationalStatusAsync(null);
            return empty;
        }

        var result = await ResyncDirtyItemsCoreAsync(dirtyIds);
        await RefreshOperationalStatusAsync(null);
        return result;
    }

    public Task<SyncDiagnosticsSnapshot> LoadSyncDiagnosticsAsync() =>
        RunExclusiveSyncDataOperationAsync(LoadSyncDiagnosticsCoreAsync);

    public Task<CreateReconciliationPreview> PreviewCreateReconciliationAsync(string localEventId) =>
        RunExclusiveSyncDataOperationAsync(async () =>
        {
            await SaveOAuthPathAsync();
            if (!await EnsureGoogleCalendarBindingAsync(allowUserConfirmation: true))
                throw new InvalidOperationException("Googleアカウント確認をキャンセルしました。予定は変更していません。");
            return await _syncService.PreviewCreateReconciliationAsync(CreateSettingsSnapshot(), localEventId);
        });

    public Task<bool> ConfirmCreateReconciliationAsync(CreateReconciliationPreview preview, bool userApproved) =>
        RunExclusiveSyncDataOperationAsync(async () =>
        {
            await SaveOAuthPathAsync();
            if (!await EnsureGoogleCalendarBindingAsync(allowUserConfirmation: true))
                throw new InvalidOperationException("Googleアカウント確認をキャンセルしました。予定は変更していません。");
            var confirmed = await _syncService.ConfirmCreateReconciliationAsync(CreateSettingsSnapshot(), preview, userApproved);
            if (confirmed)
            {
                await RefreshCalendarAsync();
                Status = "安定IDの再照合を承認し、同じ予定へローカルデータを関連付けました。";
            }
            return confirmed;
        });

    private async Task<SyncDiagnosticsSnapshot> LoadSyncDiagnosticsCoreAsync()
    {
        await SaveOAuthPathAsync();
        return await _syncService.LoadDiagnosticsAsync(CreateSettingsSnapshot());
    }

    public Task<int> RefreshGoogleReminderMetadataAsync() =>
        RunExclusiveSyncDataOperationAsync(RefreshGoogleReminderMetadataCoreAsync);

    private async Task<int> RefreshGoogleReminderMetadataCoreAsync()
    {
        await SaveOAuthPathAsync();
        if (!await EnsureGoogleCalendarBindingAsync(allowUserConfirmation: true)) return 0;
        var now = DateTimeOffset.Now;
        var updated = await _syncService.RefreshReminderMetadataAsync(
            CreateSettingsSnapshot(),
            now.AddDays(-1),
            now.AddDays(30));
        Status = $"Google通知設定を再取得しました: {updated} 件";
        await RefreshCalendarAsync();
        await RefreshOperationalStatusAsync(null);
        return updated;
    }

    public Task<SyncResult> ResyncDirtyItemsAsync(IReadOnlyCollection<string> localIds) =>
        RunExclusiveSyncDataOperationAsync(() => ResyncDirtyItemsCoreAsync(localIds));

    private async Task<SyncResult> ResyncDirtyItemsCoreAsync(IReadOnlyCollection<string> localIds)
    {
        await SaveOAuthPathAsync();
        if (!await EnsureGoogleCalendarBindingAsync(allowUserConfirmation: true))
        {
            return SyncResult.Empty("Googleアカウントの確認がキャンセルされました。");
        }
        var targetIds = localIds.ToHashSet(StringComparer.Ordinal);
        await EnsureGoogleIdentityIntegrityAsync(targetIds);
        var result = await _syncService.SyncDirtyEventsAsync(
            CreateSettingsSnapshot(), targetIds);
        await RefreshCalendarAsync();
        Status = $"{result.Message} / 未同期残数 {(await _repository.LoadDirtyEventsAsync()).Count}";
        return result;
    }

    public Task<SyncResult> ResyncFailedItemsAsync(IReadOnlyCollection<string> localIds) =>
        RunExclusiveSyncDataOperationAsync(() => ResyncFailedItemsCoreAsync(localIds));

    private async Task<SyncResult> ResyncFailedItemsCoreAsync(IReadOnlyCollection<string> localIds)
    {
        var dirtyIds = (await _repository.LoadDirtyEventsAsync())
            .Select(item => item.Id)
            .ToHashSet(StringComparer.Ordinal);
        var targets = localIds
            .Where(id => dirtyIds.Contains(id))
            .ToArray();
        if (targets.Length == 0)
        {
            var empty = SyncResult.Empty("再同期対象の失敗データは現在 dirty ではありません。");
            Status = empty.Message;
            return empty;
        }

        return await ResyncDirtyItemsCoreAsync(targets);
    }

    public Task<int> MarkDirtyItemsSyncedAsync(IReadOnlyCollection<string> localIds) =>
        RunExclusiveSyncDataOperationAsync(() => MarkDirtyItemsSyncedCoreAsync(localIds));

    private async Task<int> MarkDirtyItemsSyncedCoreAsync(IReadOnlyCollection<string> localIds)
    {
        await CreateDiagnosticsBulkBackupAsync();
        var updated = await _repository.MarkSyncedByIdsAsync(localIds);
        await RefreshCalendarAsync();
        Status = $"選択した未同期データを同期済み扱いにしました: {updated} 件";
        return updated;
    }

    public Task<SyncResult> DiscardLocalChangesAsync(IReadOnlyCollection<string> localIds) =>
        RunExclusiveSyncDataOperationAsync(() => DiscardLocalChangesCoreAsync(localIds));

    private async Task<SyncResult> DiscardLocalChangesCoreAsync(IReadOnlyCollection<string> localIds)
    {
        await CreateDiagnosticsBulkBackupAsync();
        await SaveOAuthPathAsync();
        if (!await EnsureGoogleCalendarBindingAsync(allowUserConfirmation: true))
        {
            return SyncResult.Empty("Googleアカウントの確認がキャンセルされました。");
        }
        var result = await _syncService.DiscardLocalChangesAsync(CreateSettingsSnapshot(), localIds.ToHashSet(StringComparer.Ordinal));
        await RefreshCalendarAsync();
        Status = result.Message;
        return result;
    }

    public Task ClearSyncDiagnosticsAsync() =>
        RunExclusiveSyncDataOperationAsync(ClearSyncDiagnosticsCoreAsync);

    private async Task ClearSyncDiagnosticsCoreAsync()
    {
        await _syncService.ClearSyncDiagnosticsAsync();
    }

    public async Task RunAutomaticSyncIfDueAsync()
    {
        if (Volatile.Read(ref _manualSyncFlowInProgress) != 0)
        {
            return;
        }

        var settings = CreateSettingsSnapshot();
        if (settings.AutomaticSyncIntervalMinutes is not int interval
            || !CanSynchronize(settings)
            || settings.LastAutomaticSyncAt is { } lastSync
               && DateTimeOffset.Now - lastSync < TimeSpan.FromMinutes(interval))
        {
            return;
        }

        await SynchronizeAsync(reportErrors: false, SyncInvocationKind.Automatic);
    }

    private async Task SyncAfterLocalChangeAsync()
    {
        var settings = CreateSettingsSnapshot();
        if (settings.SyncAfterLocalChange && CanSynchronize(settings))
        {
            await SynchronizeAsync(reportErrors: false, SyncInvocationKind.LocalChange);
        }
    }

    private static bool CanSynchronize(AppSettings settings)
    {
        return !string.IsNullOrWhiteSpace(settings.OAuthClientJsonPath)
            && File.Exists(settings.OAuthClientJsonPath);
    }

    private async Task EnsureGoogleIdentityIntegrityAsync(IReadOnlySet<string>? localIds = null)
    {
        var broken = (await _repository.LoadDirtyEventsAsync())
            .Where(item => localIds is null || localIds.Contains(item.Id))
            .Where(item => string.IsNullOrWhiteSpace(item.GoogleEventId))
            .Where(item => item.LastSyncedAt is not null || !string.IsNullOrWhiteSpace(item.LastSyncedGoogleEtag))
            .ToArray();
        if (broken.Length == 0)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Google Event ID が失われた同期済み予定を {broken.Length} 件検出しました。"
            + " 重複作成を防ぐため同期を中止しました。予定名と日時は診断メッセージに含めていません。"
            + " Google同期診断またはバックアップから紐付けを確認してください。");
    }

    private async Task<SyncResult?> SynchronizeAsync(
        bool reportErrors,
        SyncInvocationKind invocationKind,
        SyncPreviewApproval? previewApproval = null)
    {
        if (Volatile.Read(ref _databaseMaintenanceInProgress) != 0)
        {
            if (reportErrors)
            {
                Status = "データベースのリストア中はGoogle同期を開始できません。";
            }
            return null;
        }

        if (Interlocked.Exchange(ref _syncInProgress, 1) != 0)
        {
            if (invocationKind != SyncInvocationKind.Automatic)
            {
                RequestSyncRerun(invocationKind);
            }
            return null;
        }

        // Close the race where restore starts after the first maintenance check but
        // before this invocation acquires the sync-in-progress flag.
        if (Volatile.Read(ref _databaseMaintenanceInProgress) != 0)
        {
            Interlocked.Exchange(ref _syncInProgress, 0);
            if (reportErrors)
            {
                Status = "データベースのリストア中はGoogle同期を開始できません。";
            }
            return null;
        }

        var syncDataGateEntered = false;
        SyncResult? completedSyncResult = null;
        try
        {
            await _syncDataOperationGate.WaitAsync();
            syncDataGateEntered = true;

            // A diagnostic operation can keep the gate busy long enough for restore
            // maintenance to begin after the earlier checks. Re-check after acquiring it.
            if (Volatile.Read(ref _databaseMaintenanceInProgress) != 0)
            {
                if (reportErrors)
                {
                    Status = "データベースのリストア中はGoogle同期を開始できません。";
                }
                return null;
            }

            await SaveOAuthPathAsync();
            if (!CanSynchronize(CreateSettingsSnapshot()))
            {
                if (reportErrors)
                {
                    Status = "先にOAuth client JSONを設定してください。";
                }

                return null;
            }

            if (!await EnsureGoogleCalendarBindingAsync(allowUserConfirmation: invocationKind == SyncInvocationKind.Manual))
            {
                return null;
            }

            // Binding confirmation persists settings, so take the sync snapshot only
            // after the confirmation has completed. Otherwise this first sync would
            // still carry the pre-confirmation (unbound) settings instance.
            var syncSettings = CreateSettingsSnapshot();
            await EnsureGoogleIdentityIntegrityAsync();
            Status = "Googleカレンダーと同期中...";
            IsSynchronizing = true;
            var result = await _syncService.SyncAsync(
                syncSettings,
                refreshReminderMetadataAfterSync: invocationKind == SyncInvocationKind.Manual,
                previewApproval: previewApproval);
            completedSyncResult = result;
            var finishedAt = DateTimeOffset.Now;
            SettingsPersistenceRequest settingsSnapshot;
            lock (_settingsStateLock)
            {
                if (invocationKind == SyncInvocationKind.Manual)
                {
                    _settings.LastManualSyncAt = finishedAt;
                }
                else if (invocationKind == SyncInvocationKind.Automatic)
                {
                    _settings.LastAutomaticSyncAt = finishedAt;
                }

                settingsSnapshot = CreateSettingsPersistenceRequestUnsafe();
            }

            await PersistSettingsAsync(settingsSnapshot);
            Status = "カレンダー再読み込み中...";
            var remaining = (await _repository.LoadDirtyEventsAsync()).Count;
            try
            {
                _eventColorPalette = await _syncService.RefreshEventColorPaletteAsync();
                await ReloadAvailableCalendarsCoreAsync();
                await RefreshCalendarAsync();
            }
            catch (Exception reloadEx)
            {
                Debug.WriteLine(reloadEx.GetType().FullName);
                SyncPostCompletionWarningText = $"Google同期は完了しましたが、カレンダー再読み込みに失敗しました。画面を再読み込みして状態を確認してください。未同期残数 {remaining}";
                Status = SyncPostCompletionWarningText;
                return result;
            }

            Status = $"同期が完了しました: {result.Message} / 未同期残数 {remaining}";
            if (result.Failed > 0 || result.Conflicts > 0 || remaining > 0)
            {
                Status += "。Google同期診断を確認してください。";
                if (invocationKind != SyncInvocationKind.Manual
                    && Volatile.Read(ref _manualSyncFlowInProgress) != 0)
                {
                    SyncPostCompletionWarningText = "手動同期後に新たな未同期変更または同期上の問題があります。同期診断と未同期状態を確認してください。";
                }
            }
            return result;
        }
        catch (Exception ex) when (reportErrors)
        {
            Debug.WriteLine(ex.GetType().FullName);
            if (completedSyncResult is not null)
            {
                SyncPostCompletionWarningText = "Google同期は完了しましたが、同期後の状態更新に失敗しました。同期診断と未同期状態を確認し、状態が明確になるまで再実行しないでください。";
                Status = SyncPostCompletionWarningText;
                return completedSyncResult;
            }

            await RecordFailedSyncSafelyAsync(ex);
            Status = $"同期に失敗しました。{AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.GoogleWrite)} Google同期診断を確認してください。";
            throw;
        }
        catch (Exception ex) when (!reportErrors)
        {
            Debug.WriteLine(ex.GetType().FullName);
            if (completedSyncResult is not null)
            {
                SyncPostCompletionWarningText = "Google同期は完了しましたが、同期後の状態更新に失敗しました。同期診断と未同期状態を確認し、状態が明確になるまで再実行しないでください。";
                Status = SyncPostCompletionWarningText;
                return completedSyncResult;
            }

            if (Volatile.Read(ref _manualSyncFlowInProgress) != 0)
            {
                SyncPostCompletionWarningText = "手動同期後の追加同期に失敗しました。同期診断と未同期状態を確認してください。";
            }

            await RecordFailedSyncSafelyAsync(ex);
            Status = $"同期に失敗しました。{AppUserFacingErrorText.Format(ex, UserFacingErrorOperation.GoogleWrite)} 未同期の変更は保持されています。Google同期診断を確認してください。";
            return null;
        }
        finally
        {
            if (syncDataGateEntered)
            {
                _syncDataOperationGate.Release();
            }

            Interlocked.Exchange(ref _syncInProgress, 0);
            IsSynchronizing = false;
            var pendingInvocationKind = Interlocked.Exchange(ref _pendingSyncInvocationKind, NoPendingSyncInvocationKind);
            await RefreshOperationalStatusSafelyAsync();
            if (pendingInvocationKind != NoPendingSyncInvocationKind)
            {
                try
                {
                    await SynchronizeAsync(reportErrors: false, (SyncInvocationKind)pendingInvocationKind);
                }
                catch (Exception rerunEx)
                {
                    Debug.WriteLine(rerunEx.GetType().FullName);
                    if (Volatile.Read(ref _manualSyncFlowInProgress) != 0)
                    {
                        SyncPostCompletionWarningText = "手動同期後の追加同期に失敗しました。同期診断と未同期状態を確認してください。";
                    }
                    _logger?.LogError(rerunEx, "Queued Google calendar sync rerun failed.");
                }
            }
        }
    }

    private void EnsureSyncDataOperationAllowed()
    {
        if (Volatile.Read(ref _shutdownRequested) != 0)
        {
            throw new OperationCanceledException("アプリケーション終了のため新しいデータ操作を停止しました。");
        }

        if (Volatile.Read(ref _databaseMaintenanceInProgress) != 0)
        {
            throw new InvalidOperationException("データベースのリストア中は同期データ操作を開始できません。");
        }
    }

    private async Task RunExclusiveSyncDataOperationAsync(Func<Task> operation)
    {
        EnsureSyncDataOperationAllowed();
        await _syncDataOperationGate.WaitAsync();
        try
        {
            EnsureSyncDataOperationAllowed();
            await operation();
        }
        finally
        {
            _syncDataOperationGate.Release();
        }
    }

    private async Task<T> RunExclusiveSyncDataOperationAsync<T>(Func<Task<T>> operation)
    {
        EnsureSyncDataOperationAllowed();
        await _syncDataOperationGate.WaitAsync();
        try
        {
            EnsureSyncDataOperationAllowed();
            return await operation();
        }
        finally
        {
            _syncDataOperationGate.Release();
        }
    }

    private async Task RecordFailedSyncSafelyAsync(Exception sourceException)
    {
        try
        {
            await _syncService.RecordFailedSyncAsync(
                AppUserFacingErrorText.Format(sourceException, UserFacingErrorOperation.GoogleWrite),
                CreateSettingsSnapshot().EnableSyncDiagnostics);
        }
        catch (Exception diagnosticsEx)
        {
            Debug.WriteLine(diagnosticsEx.GetType().FullName);
            _logger?.LogError(diagnosticsEx, "Failed to persist Google sync diagnostics.");
        }
    }

    private async Task RefreshOperationalStatusSafelyAsync()
    {
        try
        {
            await RefreshOperationalStatusAsync(null);
        }
        catch (Exception statusEx)
        {
            Debug.WriteLine(statusEx.GetType().FullName);
            _logger?.LogError(statusEx, "Failed to refresh operational status after Google sync.");
        }
    }

    private void RequestSyncRerun(SyncInvocationKind invocationKind)
    {
        var requested = (int)invocationKind;
        while (true)
        {
            var current = Volatile.Read(ref _pendingSyncInvocationKind);
            if (current >= requested)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _pendingSyncInvocationKind, requested, current) == current)
            {
                return;
            }
        }
    }
}
