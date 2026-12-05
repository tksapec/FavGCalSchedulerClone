using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.App.Services;

public sealed class ReminderNotificationService : IDisposable, IAsyncDisposable
{
    private const string ReminderStateKey = "reminder:fired";
    private const string ReminderSnoozeKey = "reminder:snoozed";
    private const string ReminderHistoryKey = "reminder:history";
    private const string ReminderLastErrorKey = "reminder:last-error";
    private const string ReminderDiagnosticsKey = "reminder:diagnostics";
    private const string ReminderAttemptsKey = "reminder:attempts";
    private const int MaxHistoryCount = 50;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DiagnosticsPersistenceInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FailureAggregationWindow = TimeSpan.FromMinutes(5);
    private readonly IReminderRepository _repository;
    private readonly TimeProvider _timeProvider;
    private readonly Timer _timer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _timerTaskSync = new();
    private Task _timerCheckTask = Task.CompletedTask;
    private IReminderNotifier? _notifier;
    private bool _disposed;
    private bool _isRunning;
    private bool _acceptChecks = true;
    private bool _maintenancePaused;
    private DateTimeOffset? _startedAt;
    private DateTimeOffset? _lastDiagnosticsSavedAt;
    private string? _lastPersistedDiagnosticsSignature;
    private ReminderMonitoringSnapshot _diagnostics = ReminderMonitoringSnapshot.Stopped;

    public ReminderNotificationService(IReminderRepository repository, IReminderNotifier? notifier = null, TimeProvider? timeProvider = null)
    {
        _repository = repository;
        _notifier = notifier;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _timer = new Timer(TimerCallback, null, Timeout.Infinite, Timeout.Infinite);
    }

    public event Func<ReminderNotification, Task>? ReminderTriggered;
    public bool IsRunning => _isRunning;
    public ReminderMonitoringSnapshot CurrentDiagnostics => _diagnostics;

    // Internal deterministic observation point for cancellation tests; production leaves it unset.
    internal Action? OnRecurrenceOccurrenceExpanded { get; set; }

    public void SetNotifier(IReminderNotifier notifier)
    {
        ArgumentNullException.ThrowIfNull(notifier);
        if (ReferenceEquals(_notifier, notifier)) return;
        DisposeNotifier(_notifier);
        _notifier = notifier;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _isRunning)
        {
            return;
        }

        _isRunning = true;
        _acceptChecks = true;
        _startedAt = _timeProvider.GetLocalNow();
        try
        {
            await CheckDueRemindersAsync(_timeProvider.GetLocalNow(), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed)
            {
                _isRunning = false;
                UpdateRuntimeState(null);
                return;
            }

            try
            {
                _timer.Change(CheckInterval, CheckInterval);
            }
            catch (ObjectDisposedException) when (_disposed)
            {
                _isRunning = false;
                UpdateRuntimeState(null);
                return;
            }

            UpdateRuntimeState(_timeProvider.GetLocalNow().Add(CheckInterval));
            Debug.WriteLine("通知監視を開始しました");
        }
        catch
        {
            _isRunning = false;
            UpdateRuntimeState(null);
            throw;
        }
    }

    public void Stop()
    {
        _ = StopWithoutThrowAsync();
    }

    private async Task StopWithoutThrowAsync()
    {
        try { await StopAsync(); }
        catch (Exception) { Debug.WriteLine("通知監視の停止処理でエラーが発生しました。"); }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return;
        _acceptChecks = false;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _isRunning = false;
        UpdateRuntimeState(null);

        Task timerTask;
        lock (_timerTaskSync) timerTask = _timerCheckTask;
        try { await timerTask.WaitAsync(cancellationToken); }
        catch (OperationCanceledException) when (_disposed) { }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_disposed) await SaveDiagnosticsSafelyAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> PauseForMaintenanceAsync(CancellationToken cancellationToken = default)
    {
        var wasRunning = _isRunning;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _isRunning = false;
        Volatile.Write(ref _maintenancePaused, true);
        UpdateRuntimeState(null);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await SaveDiagnosticsAsync(force: true);
        }
        finally
        {
            _gate.Release();
        }

        return wasRunning;
    }

    public async Task ResumeAfterMaintenanceAsync(bool resumeMonitoring, CancellationToken cancellationToken = default)
    {
        Volatile.Write(ref _maintenancePaused, false);
        if (resumeMonitoring)
        {
            await StartAsync(cancellationToken);
        }
        else
        {
            UpdateRuntimeState(null);
        }
    }

    public async Task<ReminderMonitoringSnapshot> LoadDiagnosticsAsync()
    {
        var json = await _repository.LoadSettingValueAsync(ReminderDiagnosticsKey);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var persisted = JsonSerializer.Deserialize<ReminderMonitoringSnapshot>(json);
                if (persisted is not null)
                {
                    persisted = SanitizePersistedDiagnostics(persisted);
                    _lastDiagnosticsSavedAt = persisted.LastCheckAt;
                    _lastPersistedDiagnosticsSignature = CreateDiagnosticsSignature(persisted);
                    if (_diagnostics.LastCheckAt is null || persisted.LastCheckAt > _diagnostics.LastCheckAt)
                    {
                        _diagnostics = persisted;
                    }
                }
            }
            catch (JsonException)
            {
                _diagnostics = _diagnostics with { LastError = "通知診断データを読み取れません。次回判定で更新します。" };
            }
        }

        UpdateRuntimeState(_isRunning ? _timeProvider.GetLocalNow().Add(CheckInterval) : null);
        Dictionary<string, ReminderDeliveryAttempt> attempts;
        try
        {
            attempts = await LoadDeliveryAttemptsAsync();
        }
        catch (InvalidDataException exception)
        {
            _diagnostics = _diagnostics with { LastError = ReminderDiagnosticText.ForException(exception) };
            return _diagnostics;
        }
        _diagnostics = _diagnostics with
        {
            PendingDeliveryAttempts = attempts.Values.Where(item => item.RequiresUserAction).OrderByDescending(item => item.UpdatedAt).ToArray()
        };
        return _diagnostics;
    }

    public async Task CheckDueRemindersAsync(DateTimeOffset? now = null, CancellationToken cancellationToken = default)
    {
        await CheckDueRemindersAsync(now, includeAllCandidates: false, forceDiagnosticsSave: false, cancellationToken);
    }

    public async Task CheckDueRemindersDetailedAsync(DateTimeOffset? now = null, CancellationToken cancellationToken = default)
    {
        await CheckDueRemindersAsync(now, includeAllCandidates: true, forceDiagnosticsSave: true, cancellationToken);
    }

    private async Task CheckDueRemindersAsync(
        DateTimeOffset? now,
        bool includeAllCandidates,
        bool forceDiagnosticsSave,
        CancellationToken cancellationToken)
    {
        if (!_acceptChecks || _disposed) return;
        try
        {
            await CheckDueRemindersCoreAsync(now, includeAllCandidates, forceDiagnosticsSave, cancellationToken);
        }
        catch (ObjectDisposedException) when (_disposed)
        {
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            var currentTime = _timeProvider.GetLocalNow();
            var error = ReminderDiagnosticText.ForException(ex);
            _diagnostics = _diagnostics with { LastError = error, NextCheckAt = _isRunning ? currentTime.Add(CheckInterval) : null };
            try
            {
                await _repository.SaveSettingValueAsync(ReminderLastErrorKey, error);
            }
            catch (Exception)
            {
                Debug.WriteLine("通知エラーの保存に失敗しました。");
            }

            await SaveDiagnosticsSafelyAsync();
        }
    }

    private async Task CheckDueRemindersCoreAsync(
        DateTimeOffset? now,
        bool includeAllCandidates,
        bool forceDiagnosticsSave,
        CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        var current = now ?? _timeProvider.GetLocalNow();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed || !_acceptChecks || Volatile.Read(ref _maintenancePaused))
            {
                return;
            }

            var fired = await LoadFiredStateAsync();
            var snoozed = await LoadSnoozeStateAsync();
            var attempts = await LoadDeliveryAttemptsAsync();
            var attemptsChanged = false;
            foreach (var key in attempts.Keys.ToArray())
            {
                var attempt = attempts[key];
                var recovered = ReminderDeliveryLedger.RecoverInterruptedAttempt(attempt, current);
                if (recovered != attempt)
                {
                    attempts[key] = recovered;
                    attemptsChanged = true;
                }

                if (attempts[key].State == ReminderDeliveryAttemptState.Delivered)
                {
                    fired.TryAdd(key, attempts[key].UpdatedAt.ToString("O"));
                    snoozed.Remove(key);
                }

                if (attempts[key].State == ReminderDeliveryAttemptState.Delivered
                    && attempts[key].UpdatedAt < current.AddDays(-60))
                {
                    attempts.Remove(key);
                    attemptsChanged = true;
                }

                if (attempts.TryGetValue(key, out var retryAttempt)
                    && retryAttempt.State == ReminderDeliveryAttemptState.RetryScheduled)
                {
                    var retryDeadline = GetEffectiveRetryDeadline(retryAttempt, snoozed, key);
                    if (retryDeadline is null)
                    {
                        // A RetryScheduled attempt must never become an automatic send
                        // merely because its separately persisted snooze map was lost.
                        attempts[key] = retryAttempt with
                        {
                            State = ReminderDeliveryAttemptState.OutcomeUnknown,
                            RetryScheduledUntil = null,
                            UpdatedAt = current,
                            LastError = "スヌーズ期限を確認できないため、自動再通知を保留しました。通知履歴から明示的に再通知してください。"
                        };
                        attemptsChanged = true;
                    }
                    else if (retryAttempt.RetryScheduledUntil != retryDeadline)
                    {
                        // Backfill the deadline for older records whose snooze map is intact.
                        attempts[key] = retryAttempt with { RetryScheduledUntil = retryDeadline };
                        attemptsChanged = true;
                    }
                }
            }

            PruneFiredState(fired, current);
            PruneSnoozeState(snoozed, current.AddDays(-7));
            PruneCompletedSnoozes(fired, snoozed);
            if (attemptsChanged) await SaveDeliveryAttemptsAsync(attempts);

            var windowStart = current.AddDays(-1);
            var windowEnd = current.AddDays(30);
            var storedEvents = await _repository.LoadEventsAsync(windowStart, windowEnd, includeDeleted: true, cancellationToken: cancellationToken);
            var expandedEvents = RecurrenceExpansionService.ExpandForRange(
                storedEvents, windowStart, windowEnd, cancellationToken, OnRecurrenceOccurrenceExpanded);
            var candidateDiagnostics = new List<ReminderCandidateDiagnostic>();
            var dueNotifications = new List<ReminderNotification>();
            var reminderConfiguredCount = 0;
            var noReminderCount = 0;
            var firedExcludedCount = 0;
            var snoozedExcludedCount = 0;

            foreach (var calendarEvent in expandedEvents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (calendarEvent.IsTodoLike)
                {
                    reminderConfiguredCount++;
                    var todoNotification = CreateTodoReminderNotification(calendarEvent);
                    var todoIsFired = fired.ContainsKey(todoNotification.OccurrenceKey);
                    var todoSnoozedUntil = GetSnoozedUntil(todoNotification.OccurrenceKey, snoozed, attempts);
                    var todoIsDue = todoNotification.RemindAt <= current;
                    string todoReason;
                    if (calendarEvent.IsTodoDone)
                    {
                        todoReason = "完了ToDo";
                    }
                    else if (todoSnoozedUntil is not null && todoSnoozedUntil > current)
                    {
                        snoozedExcludedCount++;
                        todoReason = "スヌーズ中";
                    }
                    else if (todoIsFired && todoSnoozedUntil is null)
                    {
                        firedExcludedCount++;
                        todoReason = "発火済み";
                    }
                    else if (!todoIsDue)
                    {
                        todoReason = "ToDo固定通知時刻前";
                    }
                    else if (current >= TodoReminderPolicy.GetDueDayEnd(calendarEvent.Start.Date))
                    {
                        todoReason = "期限日終了済み";
                    }
                    else
                    {
                        todoReason = todoSnoozedUntil is not null ? "スヌーズ期限到達" : "ToDo固定通知対象";
                        dueNotifications.Add(todoNotification);
                    }

                    candidateDiagnostics.Add(CreateCandidateDiagnostic(
                        calendarEvent, current, null, todoNotification, todoIsDue, todoIsFired, todoSnoozedUntil, todoReason));
                    continue;
                }

                var googleReminderReason = GetGoogleReminderDiagnosticReason(calendarEvent);
                var appReminderMinutes = calendarEvent.EffectiveAppReminderMinutesBeforeStart;
                if (appReminderMinutes.Count != 1
                    || calendarEvent.ReminderMinutesBeforeStart != appReminderMinutes[0]
                    || !calendarEvent.IsAppReminderEnabled)
                {
                    if (appReminderMinutes.Count == 0)
                    {
                        noReminderCount++;
                        if (includeAllCandidates || calendarEvent.IsGoogleEmailReminderEnabled || calendarEvent.GoogleReminderMetadata?.HasGoogleReminder == true)
                        {
                            candidateDiagnostics.Add(CreateCandidateDiagnostic(
                                calendarEvent,
                                current,
                                null,
                                null,
                                false,
                                false,
                                null,
                                googleReminderReason ?? "アプリ内通知なし"));
                        }

                        continue;
                    }

                    reminderConfiguredCount++;
                    foreach (var expandedReminderMinutes in appReminderMinutes)
                    {
                        var expandedNotification = CreateReminderNotification(calendarEvent, current, expandedReminderMinutes);
                        if (expandedNotification is null)
                        {
                            candidateDiagnostics.Add(CreateCandidateDiagnostic(calendarEvent, current, expandedReminderMinutes, null, false, false, null, "通知情報を作成できません"));
                            continue;
                        }

                        var expandedIsFired = fired.ContainsKey(expandedNotification.OccurrenceKey);
                        var expandedSnoozedUntil = GetSnoozedUntil(expandedNotification.OccurrenceKey, snoozed, attempts);
                        var expandedIsDue = expandedNotification.RemindAt <= current;
                        string expandedReason;
                        if (calendarEvent.IsTodoDone)
                        {
                            expandedReason = "完了ToDo";
                        }
                        else if (expandedSnoozedUntil is not null && expandedSnoozedUntil > current)
                        {
                            snoozedExcludedCount++;
                            expandedReason = "スヌーズ中";
                        }
                        else if (expandedIsFired && expandedSnoozedUntil is null)
                        {
                            firedExcludedCount++;
                            expandedReason = "発火済み";
                        }
                        else if (!expandedIsDue)
                        {
                            expandedReason = googleReminderReason ?? "通知時刻未到達";
                        }
                        else if (IsPastForReminder(calendarEvent, current, expandedReminderMinutes))
                        {
                            expandedReason = calendarEvent.IsAllDay ? "終了済みの予定" : "開始済みの予定";
                        }
                        else
                        {
                            expandedReason = expandedSnoozedUntil is not null ? "スヌーズ期限到達" : "通知対象";
                            dueNotifications.Add(expandedNotification);
                        }

                        candidateDiagnostics.Add(CreateCandidateDiagnostic(calendarEvent, current, expandedReminderMinutes, expandedNotification, expandedIsDue, expandedIsFired, expandedSnoozedUntil, expandedReason));
                    }

                    continue;
                }

                if (calendarEvent.ReminderMinutesBeforeStart is not int reminderMinutes)
                {
                    noReminderCount++;
                    if (includeAllCandidates || calendarEvent.GoogleReminderMetadata?.HasGoogleReminder == true)
                    {
                        candidateDiagnostics.Add(CreateCandidateDiagnostic(
                            calendarEvent,
                            current,
                            null,
                            null,
                            false,
                            false,
                            null,
                            googleReminderReason ?? "通知設定なし"));
                    }
                    continue;
                }

                if (!calendarEvent.IsAppReminderEnabled)
                {
                    noReminderCount++;
                    if (includeAllCandidates || calendarEvent.IsGoogleEmailReminderEnabled || calendarEvent.GoogleReminderMetadata?.HasGoogleReminder == true)
                    {
                        candidateDiagnostics.Add(CreateCandidateDiagnostic(
                            calendarEvent,
                            current,
                            reminderMinutes,
                            null,
                            false,
                            false,
                            null,
                            "アプリ内通知なし"));
                    }
                    continue;
                }

                reminderConfiguredCount++;
                var notification = CreateReminderNotification(calendarEvent, current);
                if (notification is null)
                {
                    candidateDiagnostics.Add(CreateCandidateDiagnostic(calendarEvent, current, reminderMinutes, null, false, false, null, "通知情報を作成できません"));
                    continue;
                }

                var isFired = fired.ContainsKey(notification.OccurrenceKey);
                var snoozedUntil = GetSnoozedUntil(notification.OccurrenceKey, snoozed, attempts);
                var isDue = notification.RemindAt <= current;
                string reason;
                if (calendarEvent.IsTodoDone)
                {
                    reason = "完了ToDo";
                }
                else if (snoozedUntil is not null && snoozedUntil > current)
                {
                    snoozedExcludedCount++;
                    reason = "スヌーズ中";
                }
                else if (isFired && snoozedUntil is null)
                {
                    firedExcludedCount++;
                    reason = "既に発火済み";
                }
                else if (!isDue)
                {
                    reason = googleReminderReason ?? "通知時刻未到達";
                }
                else if (IsPastForReminder(calendarEvent, current, reminderMinutes))
                {
                    reason = calendarEvent.IsAllDay ? "終了済みの予定" : "開始済みの予定";
                }
                else
                {
                    reason = snoozedUntil is not null ? "スヌーズ期限到達" : "通知対象";
                    dueNotifications.Add(notification);
                }

                candidateDiagnostics.Add(CreateCandidateDiagnostic(calendarEvent, current, reminderMinutes, notification, isDue, isFired, snoozedUntil, reason));
            }

            dueNotifications = dueNotifications.OrderBy(item => item.RemindAt).ThenBy(item => item.EventStart).ToList();
            var diagnosticIndexByOccurrenceKey = new Dictionary<string, int>(StringComparer.Ordinal);
            if (dueNotifications.Count > 0)
            {
                for (var index = 0; index < candidateDiagnostics.Count; index++)
                {
                    var occurrenceKey = candidateDiagnostics[index].OccurrenceKey;
                    if (!string.IsNullOrEmpty(occurrenceKey))
                    {
                        diagnosticIndexByOccurrenceKey.TryAdd(occurrenceKey, index);
                    }
                }
            }

            var blockedAttempts = new Dictionary<string, ReminderDeliveryAttempt>(StringComparer.Ordinal);
            foreach (var notification in dueNotifications)
            {
                if (attempts.TryGetValue(notification.OccurrenceKey, out var previousAttempt)
                    && previousAttempt.State != ReminderDeliveryAttemptState.RetryScheduled
                    && ReminderDeliveryLedger.BlocksAutomaticDelivery(previousAttempt))
                {
                    blockedAttempts.TryAdd(notification.OccurrenceKey, previousAttempt);
                }
            }

            foreach (var (occurrenceKey, previousAttempt) in blockedAttempts)
            {
                if (diagnosticIndexByOccurrenceKey.TryGetValue(occurrenceKey, out var diagnosticIndex))
                {
                    candidateDiagnostics[diagnosticIndex] = candidateDiagnostics[diagnosticIndex] with
                    {
                        Reason = previousAttempt.StateText,
                        ErrorMessage = previousAttempt.LastError
                    };
                }
            }

            if (blockedAttempts.Count > 0)
            {
                var writeIndex = 0;
                for (var readIndex = 0; readIndex < dueNotifications.Count; readIndex++)
                {
                    var notification = dueNotifications[readIndex];
                    if (blockedAttempts.ContainsKey(notification.OccurrenceKey)) continue;
                    dueNotifications[writeIndex++] = notification;
                }

                dueNotifications.RemoveRange(writeIndex, dueNotifications.Count - writeIndex);
            }

            var sourceEventById = new Dictionary<string, CalendarEvent>(StringComparer.Ordinal);
            if (dueNotifications.Count > 0)
            {
                foreach (var calendarEvent in expandedEvents)
                {
                    sourceEventById.TryAdd(calendarEvent.Id, calendarEvent);
                }
            }

            var succeededCount = 0;
            var failedCount = 0;

            foreach (var notification in dueNotifications)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sourceEvent = sourceEventById[notification.EventId];
                var hadPriorAttempt = attempts.TryGetValue(notification.OccurrenceKey, out var priorAttempt);
                var attempt = CreateDeliveryAttempt(sourceEvent, notification, current) with
                {
                    State = ReminderDeliveryAttemptState.InFlight,
                    AttemptCount = hadPriorAttempt ? priorAttempt!.AttemptCount + 1 : 1
                };
                attempts[notification.OccurrenceKey] = attempt;
                await SaveDeliveryAttemptsAsync(attempts);
                if (cancellationToken.IsCancellationRequested)
                {
                    if (hadPriorAttempt) attempts[notification.OccurrenceKey] = priorAttempt!;
                    else attempts.Remove(notification.OccurrenceKey);
                    await SaveDeliveryAttemptsAsync(attempts);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var result = await TryDispatchNotificationAsync(notification, cancellationToken);
                if (result.Succeeded)
                {
                    succeededCount++;
                    attempts[notification.OccurrenceKey] = attempt with
                    {
                        State = ReminderDeliveryAttemptState.Delivered,
                        UpdatedAt = current,
                        LastError = null
                    };
                    await SaveDeliveryAttemptsAsync(attempts);
                    fired[notification.OccurrenceKey] = current.ToString("O");
                    snoozed.Remove(notification.OccurrenceKey);
                    await SaveFiredStateAsync(fired);
                    await SaveSnoozeStateAsync(snoozed);
                    await AddHistoryAsync(notification, current, null, deliverySucceeded: true, deliveryMethod: result.DeliveryMethod, result.UsedMessageBoxFallback, result.MessageBoxRole, result.ToastVerified, result.ToastStatus, result.SoundStatus, result.SoundError, deliveryError: null);
                }
                else
                {
                    failedCount++;
                    attempts[notification.OccurrenceKey] = attempt with
                    {
                        State = ReminderDeliveryAttemptState.OutcomeUnknown,
                        UpdatedAt = current,
                        LastError = result.ErrorMessage
                    };
                    await SaveDeliveryAttemptsAsync(attempts);
                    if (diagnosticIndexByOccurrenceKey.TryGetValue(notification.OccurrenceKey, out var diagnosticIndex))
                    {
                        candidateDiagnostics[diagnosticIndex] = candidateDiagnostics[diagnosticIndex] with
                        {
                            Reason = "結果不明・自動再送保留",
                            ErrorMessage = result.ErrorMessage
                        };
                    }
                    await AddHistoryAsync(notification, current, null, deliverySucceeded: false, deliveryMethod: result.DeliveryMethod, result.UsedMessageBoxFallback, result.MessageBoxRole, result.ToastVerified, result.ToastStatus, result.SoundStatus, result.SoundError, deliveryError: result.ErrorMessage);
                    await _repository.SaveSettingValueAsync(ReminderLastErrorKey, result.ErrorMessage);
                }
            }

            await SaveFiredStateAsync(fired);
            await SaveSnoozeStateAsync(snoozed);
            if (failedCount == 0)
            {
                await _repository.SaveSettingValueAsync(ReminderLastErrorKey, null);
            }

            var lastError = SanitizeOptionalPersistedError(
                await _repository.LoadSettingValueAsync(ReminderLastErrorKey));
            _diagnostics = new ReminderMonitoringSnapshot(
                _isRunning, _startedAt, current, _isRunning ? current.Add(CheckInterval) : null,
                storedEvents.Count, expandedEvents.Count, reminderConfiguredCount, noReminderCount, expandedEvents.Count,
                dueNotifications.Count, firedExcludedCount, snoozedExcludedCount, succeededCount, failedCount,
                lastError, candidateDiagnostics)
            {
                PendingDeliveryAttempts = attempts.Values
                    .Where(item => item.RequiresUserAction)
                    .OrderByDescending(item => item.UpdatedAt)
                    .ToArray()
            };
            await SaveDiagnosticsAsync(forceDiagnosticsSave, current);
            Debug.WriteLine($"""
                Reminder check current={current:O}
                  storedEvents={storedEvents.Count} expandedEvents={expandedEvents.Count}
                  reminderConfigured={reminderConfiguredCount} noReminder={noReminderCount} candidates={expandedEvents.Count} savedCandidates={candidateDiagnostics.Count} detailed={includeAllCandidates} due={dueNotifications.Count}
                  firedExcluded={firedExcludedCount} snoozedExcluded={snoozedExcludedCount}
                  succeeded={succeededCount} failed={failedCount}
                  zeroReason={(dueNotifications.Count == 0 ? string.Join(", ", candidateDiagnostics.GroupBy(item => item.Reason).Select(group => $"{group.Key}={group.Count()}")) : "n/a")}
                """);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SnoozeAsync(string occurrenceKey, int minutes, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(occurrenceKey) || minutes <= 0)
        {
            return;
        }

        var current = now ?? _timeProvider.GetLocalNow();
        await _gate.WaitAsync();
        try
        {
            if (Volatile.Read(ref _maintenancePaused))
            {
                return;
            }

            var snoozed = await LoadSnoozeStateAsync();
            var snoozeUntil = current.AddMinutes(minutes);
            snoozed[occurrenceKey] = snoozeUntil.ToString("O");
            var updates = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [ReminderSnoozeKey] = JsonSerializer.Serialize(snoozed)
            };
            var attempts = await LoadDeliveryAttemptsAsync();
            if (attempts.TryGetValue(occurrenceKey, out var attempt)
                && attempt.State is ReminderDeliveryAttemptState.Delivered or ReminderDeliveryAttemptState.OutcomeUnknown
                    or ReminderDeliveryAttemptState.Failed or ReminderDeliveryAttemptState.RetryScheduled)
            {
                attempts[occurrenceKey] = attempt with
                {
                    State = ReminderDeliveryAttemptState.RetryScheduled,
                    UpdatedAt = current,
                    LastError = null,
                    RetryScheduledUntil = snoozeUntil
                };
                updates[ReminderAttemptsKey] = attempts.Count == 0 ? null : JsonSerializer.Serialize(attempts);
            }
            var history = (await LoadHistoryAsync()).ToList();
            var historyItem = history.FirstOrDefault(entry => string.Equals(entry.OccurrenceKey, occurrenceKey, StringComparison.Ordinal));
            if (historyItem is not null)
            {
                historyItem.SnoozedUntil = snoozeUntil;
                updates[ReminderHistoryKey] = history.Count == 0 ? null : JsonSerializer.Serialize(history.Take(MaxHistoryCount).ToList());
            }

            // The snooze, delivery-attempt transition, and history update describe one user action.
            // Persist them atomically so a mid-write failure cannot leave a partial snooze.
            await _repository.SaveSettingValuesAsync(updates);
            var candidateIndex = _diagnostics.Candidates.ToList().FindIndex(item => item.OccurrenceKey == occurrenceKey);
            if (candidateIndex >= 0)
            {
                var candidates = _diagnostics.Candidates.ToArray();
                candidates[candidateIndex] = candidates[candidateIndex] with
                {
                    CheckedAt = current,
                    IsDue = false,
                    SnoozedUntil = snoozeUntil,
                    Reason = "スヌーズ中"
                };
                _diagnostics = _diagnostics with { Candidates = candidates };
            }

            try { await SaveDiagnosticsAsync(force: true, current); }
            catch (Exception) { Debug.WriteLine("通知監視の停止処理でエラーが発生しました。"); }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ReminderHistoryItem>> LoadHistoryAsync()
    {
        var json = await _repository.LoadSettingValueAsync(ReminderHistoryKey);
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return (JsonSerializer.Deserialize<List<ReminderHistoryItem?>>(json) ?? [])
                .OfType<ReminderHistoryItem>()
                .Select(SanitizePersistedHistoryItem)
                .ToArray();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            Debug.WriteLine("通知履歴の保存データを読み取れません。");
            return [];
        }
    }

    public async Task<bool> RetryDeliveryAttemptAsync(string occurrenceKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(occurrenceKey)) return false;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed || Volatile.Read(ref _maintenancePaused)) return false;
            var attempts = await LoadDeliveryAttemptsAsync();
            if (!attempts.TryGetValue(occurrenceKey, out var attempt)
                || !ReminderDeliveryLedger.CanRetryAfterExplicitApproval(attempt))
            {
                return false;
            }

            var sourceEvent = await _repository.FindEventByIdAsync(attempt.SourceEventId)
                ?? throw new InvalidOperationException("元の予定が見つからないため再通知しませんでした。予定を確認してください。");
            if (sourceEvent.IsDeleted
                || sourceEvent.UpdatedAt.UtcTicks != attempt.SourceRevisionUtcTicks
                || !string.Equals(sourceEvent.CalendarId, attempt.CalendarId, StringComparison.Ordinal)
                || (attempt.IsTodoLike && sourceEvent.IsTodoDone))
            {
                throw new InvalidOperationException("予定の内容・所属カレンダー・ToDo完了状態が通知時から変わっています。最新の通知判定を実行してください。");
            }

            var occurrence = new CalendarEvent
            {
                Start = attempt.EventStart,
                End = attempt.EventStart + (sourceEvent.End - sourceEvent.Start),
                IsAllDay = sourceEvent.IsAllDay
            };
            var current = _timeProvider.GetLocalNow();
            if (attempt.IsTodoLike
                ? DateOnly.FromDateTime(attempt.EventStart.Date) < DateOnly.FromDateTime(current.Date)
                : IsPastForReminder(occurrence, current, attempt.ReminderMinutesBeforeStart ?? 0))
            {
                throw new InvalidOperationException("通知時刻を過ぎたため再通知できません。対象の予定またはToDoを確認してください。");
            }

            var notification = new ReminderNotification(
                attempt.OccurrenceKey,
                attempt.EventId,
                attempt.Title,
                attempt.DateDisplayText,
                attempt.RemindAt,
                attempt.EventStart,
                attempt.OccurrenceStart,
                attempt.CalendarId,
                attempt.IsTodoLike);
            var sending = attempt with
            {
                State = ReminderDeliveryAttemptState.InFlight,
                AttemptCount = attempt.AttemptCount + 1,
                UpdatedAt = current,
                LastError = null,
                RetryScheduledUntil = null
            };
            attempts[occurrenceKey] = sending;
            await SaveDeliveryAttemptsAsync(attempts);

            var result = await TryDispatchNotificationAsync(notification, cancellationToken);
            if (result.Succeeded)
            {
                attempts[occurrenceKey] = sending with { State = ReminderDeliveryAttemptState.Delivered, UpdatedAt = current };
                await SaveDeliveryAttemptsAsync(attempts);
                var fired = await LoadFiredStateAsync();
                fired[occurrenceKey] = current.ToString("O");
                await SaveFiredStateAsync(fired);
                var snoozed = await LoadSnoozeStateAsync();
                snoozed.Remove(occurrenceKey);
                await SaveSnoozeStateAsync(snoozed);
                await AddHistoryAsync(notification, current, null,
                    deliverySucceeded: true,
                    deliveryMethod: result.DeliveryMethod,
                    usedMessageBoxFallback: result.UsedMessageBoxFallback,
                    messageBoxRole: result.MessageBoxRole,
                    toastVerified: result.ToastVerified,
                    toastStatus: result.ToastStatus,
                    soundStatus: result.SoundStatus,
                    soundError: result.SoundError,
                    deliveryError: null);
            }
            else
            {
                attempts[occurrenceKey] = sending with
                {
                    State = ReminderDeliveryAttemptState.OutcomeUnknown,
                    UpdatedAt = current,
                    LastError = result.ErrorMessage
                };
                await SaveDeliveryAttemptsAsync(attempts);
                await AddHistoryAsync(notification, current, null,
                    deliverySucceeded: false,
                    deliveryMethod: result.DeliveryMethod,
                    usedMessageBoxFallback: result.UsedMessageBoxFallback,
                    messageBoxRole: result.MessageBoxRole,
                    toastVerified: result.ToastVerified,
                    toastStatus: result.ToastStatus,
                    soundStatus: result.SoundStatus,
                    soundError: result.SoundError,
                    deliveryError: result.ErrorMessage);
                await _repository.SaveSettingValueAsync(ReminderLastErrorKey, result.ErrorMessage);
            }

            _diagnostics = _diagnostics with
            {
                PendingDeliveryAttempts = attempts.Values.Where(item => item.RequiresUserAction).OrderByDescending(item => item.UpdatedAt).ToArray()
            };
            await SaveDiagnosticsAsync(force: true, current);
            return result.Succeeded;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> ShowTestNotificationAsync(CancellationToken cancellationToken = default)
    {
        return (await ShowTestNotificationDetailedAsync(null, cancellationToken)).Succeeded;
    }

    public async Task<bool> ShowTestNotificationAsync(IReminderNotifier? notifier, CancellationToken cancellationToken = default)
    {
        return (await ShowTestNotificationDetailedAsync(notifier, cancellationToken)).Succeeded;
    }

    public async Task<ReminderTestNotificationResult> ShowTestNotificationDetailedAsync(IReminderNotifier? notifier, CancellationToken cancellationToken = default)
    {
        var current = _timeProvider.GetLocalNow();
        var notification = new ReminderNotification(
            $"test:{current.UtcTicks}",
            "test",
            "Test reminder",
            current.ToString("yyyy/MM/dd HH:mm"),
            current,
            current,
            current,
            GoogleCalendarDefaults.PrimaryCalendarId,
            IsTodoLike: false);

        var result = await TryDispatchNotificationAsync(notification, cancellationToken, notifier);
        await AddHistoryAsync(notification, current, null, result.Succeeded, result.DeliveryMethod, result.UsedMessageBoxFallback, result.MessageBoxRole, result.ToastVerified, result.ToastStatus, result.SoundStatus, result.SoundError, result.ErrorMessage);
        if (!result.Succeeded)
        {
            await _repository.SaveSettingValueAsync(ReminderLastErrorKey, result.ErrorMessage);
        }

        return new ReminderTestNotificationResult(
            result.Succeeded,
            result.DeliveryMethod,
            result.UsedMessageBoxFallback,
            result.MessageBoxRole,
            result.ToastVerified,
            result.ToastStatus,
            result.SoundStatus,
            result.SoundError,
            result.ErrorMessage);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _acceptChecks = false;
        _isRunning = false;
        UpdateRuntimeState(null);
        _timer.Dispose();
        // A synchronous emergency dispose cannot safely dispose the gate while an async
        // repository operation may still be releasing it. Normal shutdown uses DisposeAsync.
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await StopAsync();
        _disposed = true;
        _timer.Dispose();
        _gate.Dispose();
        DisposeNotifier(_notifier);
        _notifier = null;
    }

    private static void DisposeNotifier(IReminderNotifier? notifier)
    {
        if (notifier is IDisposable disposable) disposable.Dispose();
    }

    private void TimerCallback(object? state)
    {
        lock (_timerTaskSync)
        {
            if (!_isRunning || _disposed || _maintenancePaused || !_timerCheckTask.IsCompleted) return;
            _timerCheckTask = RunTimerCheckAsync();
        }
    }

    private async Task RunTimerCheckAsync()
    {
        try
        {
            await CheckDueRemindersAsync();
        }
        catch (Exception)
        {
            Debug.WriteLine("通知タイマーの処理でエラーが発生しました。");
        }
    }

    private async Task<ReminderDeliveryResult> TryDispatchNotificationAsync(
        ReminderNotification notification,
        CancellationToken cancellationToken,
        IReminderNotifier? notifierOverride = null)
    {
        try
        {
            var dispatched = false;
            var notifier = notifierOverride ?? _notifier;
            if (notifier is not null)
            {
                await notifier.ShowAsync(notification, cancellationToken);
                dispatched = true;
            }

            if (ReminderTriggered is { } triggered)
            {
                foreach (var handler in triggered.GetInvocationList().Cast<Func<ReminderNotification, Task>>())
                {
                    await handler(notification);
                }
                dispatched = true;
            }

            var metadata = notifier as IReminderNotifierMetadata;
            var soundStatus = metadata?.SoundStatus ?? ReminderSoundStatus.NotConfigured;
            return dispatched
                ? ReminderDeliveryResult.Success(metadata?.DeliveryMethodName ?? notifier?.GetType().Name ?? "ReminderTriggered", metadata?.UsedMessageBoxFallback ?? false, metadata?.MessageBoxRole ?? MessageBoxNotificationRole.None, metadata?.ToastVerified ?? false, ReminderDiagnosticText.SanitizeToastStatus(metadata?.ToastStatus), soundStatus, ReminderDiagnosticText.SanitizeSoundError(soundStatus))
                : ReminderDeliveryResult.Failure("none", "通知方法が設定されていません。通知設定を確認してください。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("通知の表示処理に失敗しました。詳細な例外内容は記録しません。");
            var notifier = notifierOverride ?? _notifier;
            var metadata = notifier as IReminderNotifierMetadata;
            var soundStatus = metadata?.SoundStatus ?? ReminderSoundStatus.NotConfigured;
            return ReminderDeliveryResult.Failure(
                metadata?.DeliveryMethodName ?? notifier?.GetType().Name ?? "unknown",
                ReminderDiagnosticText.ForException(ex),
                metadata?.UsedMessageBoxFallback ?? false,
                metadata?.MessageBoxRole ?? MessageBoxNotificationRole.None,
                metadata?.ToastVerified ?? false,
                ReminderDiagnosticText.SanitizeToastStatus(metadata?.ToastStatus),
                soundStatus,
                ReminderDiagnosticText.SanitizeSoundError(soundStatus));
        }
    }

    private static bool ShouldConsiderReminder(CalendarEvent calendarEvent)
    {
        return !calendarEvent.IsDeleted
            && !calendarEvent.IsTodoDone
            && calendarEvent.ReminderMinutesBeforeStart is >= 0;
    }

    private static DateTimeOffset? TryGetSnoozedUntil(IReadOnlyDictionary<string, string> snoozed, string occurrenceKey)
    {
        return snoozed.TryGetValue(occurrenceKey, out var value)
               && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
               && parsed != default
            ? parsed
            : null;
    }

    private static DateTimeOffset? GetSnoozedUntil(
        string occurrenceKey,
        IReadOnlyDictionary<string, string> snoozed,
        IReadOnlyDictionary<string, ReminderDeliveryAttempt> attempts)
    {
        return attempts.TryGetValue(occurrenceKey, out var attempt)
               && attempt.State == ReminderDeliveryAttemptState.RetryScheduled
            ? GetEffectiveRetryDeadline(attempt, snoozed, occurrenceKey)
            : TryGetSnoozedUntil(snoozed, occurrenceKey);
    }

    private static DateTimeOffset? GetEffectiveRetryDeadline(
        ReminderDeliveryAttempt attempt,
        IReadOnlyDictionary<string, string> snoozed,
        string occurrenceKey)
    {
        var persistedDeadline = attempt.RetryScheduledUntil is { } value && value != default ? value : (DateTimeOffset?)null;
        var mappedDeadline = TryGetSnoozedUntil(snoozed, occurrenceKey);
        if (persistedDeadline is null) return mappedDeadline;
        if (mappedDeadline is null) return persistedDeadline;
        return persistedDeadline.Value >= mappedDeadline.Value ? persistedDeadline : mappedDeadline;
    }

    private static ReminderCandidateDiagnostic CreateCandidateDiagnostic(
        CalendarEvent calendarEvent,
        DateTimeOffset current,
        int? reminderMinutes,
        ReminderNotification? notification,
        bool isDue,
        bool isFired,
        DateTimeOffset? snoozedUntil,
        string reason)
    {
        return new ReminderCandidateDiagnostic(
            calendarEvent.Id, calendarEvent.Title, notification?.OccurrenceKey ?? "", reminderMinutes,
            calendarEvent.Start, notification?.RemindAt, current, isDue, isFired, snoozedUntil, reason,
            calendarEvent.GoogleReminderMetadata?.UseDefault,
            FormatMinutes(calendarEvent.GoogleReminderMetadata?.PopupMinutes),
            FormatMinutes(calendarEvent.GoogleReminderMetadata?.EmailMinutes),
            FormatDefaultReminders(calendarEvent.GoogleReminderMetadata),
            calendarEvent.GoogleReminderMetadata?.AdoptedReminderMinutes,
            GetReminderDifferenceText(calendarEvent));
    }

    private static string? GetGoogleReminderDiagnosticReason(CalendarEvent calendarEvent)
    {
        var metadata = calendarEvent.GoogleReminderMetadata;
        if (metadata is null || !metadata.HasGoogleReminder)
        {
            return null;
        }

        if (metadata.HasEmailOnly && metadata.AdoptedReminderMinutes is null)
        {
            return "Googleメール通知のみ（本ツールのポップアップ通知対象外）";
        }

        if (metadata.AdoptedReminderMinutes != calendarEvent.PrimaryAppReminderMinutesBeforeStart)
        {
            return "通知設定差分あり";
        }

        if (metadata.UseDefault == true)
        {
            return "Google既定通知あり";
        }

        return null;
    }

    private static string GetReminderDifferenceText(CalendarEvent calendarEvent)
    {
        var metadata = calendarEvent.GoogleReminderMetadata;
        if (metadata is null || !metadata.HasGoogleReminder)
        {
            return calendarEvent.IsAppReminderEnabled || calendarEvent.IsGoogleEmailReminderEnabled
                ? FormatSeparatedReminderText(calendarEvent)
                : "";
        }

        var appReminderMinutes = calendarEvent.EffectiveAppReminderMinutesBeforeStart;
        var googleEmailReminderMinutes = calendarEvent.EffectiveGoogleEmailReminderMinutesBeforeStart;
        if (appReminderMinutes.Count != 1 || googleEmailReminderMinutes.Count > 0)
        {
            return FormatSeparatedReminderText(calendarEvent);
        }

        if (metadata.HasEmailOnly && metadata.AdoptedReminderMinutes is null)
        {
            return "Googleメール通知のみ";
        }

        if (metadata.AdoptedReminderMethod is "email" or "default-email")
        {
            return metadata.AdoptedReminderMinutes == appReminderMinutes[0]
                ? FormatSeparatedReminderText(calendarEvent)
                : "Google email通知設定差分あり";
        }

        if (metadata.AdoptedReminderMinutes != appReminderMinutes[0])
        {
            return "通知設定差分あり";
        }

        return "";
    }

    private static string FormatSeparatedReminderText(CalendarEvent calendarEvent)
    {
        var appReminderMinutes = calendarEvent.EffectiveAppReminderMinutesBeforeStart;
        var googleEmailReminderMinutes = calendarEvent.EffectiveGoogleEmailReminderMinutesBeforeStart;
        var appText = appReminderMinutes.Count > 0
            ? $"アプリ内通知: {GoogleReminderDisplayFormatter.FormatReminderMinutes(appReminderMinutes)}"
            : "アプリ内通知: なし";
        var emailText = googleEmailReminderMinutes.Count > 0
            ? $"Googleメール通知: {GoogleReminderDisplayFormatter.FormatReminderMinutes(googleEmailReminderMinutes)}"
            : GoogleReminderDisplayFormatter.FormatEmailReminderText(calendarEvent.GoogleReminderMetadata);
        return $"{appText} / {emailText}";
    }

    private static string FormatDefaultReminders(GoogleReminderMetadata? metadata)
    {
        if (metadata is null)
        {
            return "";
        }

        var parts = new List<string>();
        var popup = FormatMinutes(metadata.DefaultPopupMinutes);
        if (!string.IsNullOrWhiteSpace(popup))
        {
            parts.Add($"popup {popup}");
        }

        var email = FormatMinutes(metadata.DefaultEmailMinutes);
        if (!string.IsNullOrWhiteSpace(email))
        {
            parts.Add($"email {email}");
        }

        if (metadata.UseDefault == true && parts.Count == 0)
        {
            return "使用（分数未取得）";
        }

        return string.Join(", ", parts);
    }

    private static string FormatMinutes(IEnumerable<int>? values)
    {
        var minutes = values?.Distinct().Order().ToArray() ?? [];
        return minutes.Length == 0 ? "" : string.Join(", ", minutes.Select(item => $"{item}分前"));
    }

    private static ReminderMonitoringSnapshot SanitizePersistedDiagnostics(ReminderMonitoringSnapshot snapshot) => snapshot with
    {
        LastError = SanitizeOptionalPersistedError(snapshot.LastError),
        Candidates = snapshot.Candidates.Select(item => item with
        {
            ErrorMessage = SanitizeOptionalPersistedError(item.ErrorMessage)
        }).ToArray(),
        PendingDeliveryAttempts = snapshot.PendingDeliveryAttempts.Select(item => item with
        {
            LastError = SanitizeOptionalPersistedError(item.LastError)
        }).ToArray()
    };

    private static ReminderHistoryItem SanitizePersistedHistoryItem(ReminderHistoryItem item)
    {
        item.DeliveryError = SanitizeOptionalPersistedError(item.DeliveryError);
        item.SoundError = ReminderDiagnosticText.SanitizeSoundError(item.SoundStatus);
        item.ToastStatus = ReminderDiagnosticText.SanitizeToastStatus(item.ToastStatus);
        return item;
    }

    private static string? SanitizeOptionalPersistedError(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : ReminderDiagnosticText.SanitizePersistedError(value);

    private async Task SaveDiagnosticsAsync(bool force = false, DateTimeOffset? current = null)
    {
        var savedAt = current ?? _timeProvider.GetLocalNow();
        var signature = CreateDiagnosticsSignature(_diagnostics);
        var intervalElapsed = _lastDiagnosticsSavedAt is null
            || savedAt - _lastDiagnosticsSavedAt >= DiagnosticsPersistenceInterval;
        if (!force
            && !intervalElapsed
            && string.Equals(signature, _lastPersistedDiagnosticsSignature, StringComparison.Ordinal))
        {
            return;
        }

        await _repository.SaveSettingValueAsync(ReminderDiagnosticsKey, JsonSerializer.Serialize(_diagnostics));
        _lastDiagnosticsSavedAt = savedAt;
        _lastPersistedDiagnosticsSignature = signature;
    }

    private async Task SaveDiagnosticsSafelyAsync()
    {
        try
        {
            await SaveDiagnosticsAsync(force: true);
        }
        catch (Exception)
        {
            Debug.WriteLine("通知診断の保存に失敗しました。");
        }
    }

    private static string CreateDiagnosticsSignature(ReminderMonitoringSnapshot snapshot)
    {
        var normalized = snapshot with
        {
            LastCheckAt = null,
            NextCheckAt = null,
            Candidates = snapshot.Candidates
                .Select(item => item with { CheckedAt = default })
                .ToArray()
        };
        return JsonSerializer.Serialize(normalized);
    }

    private void UpdateRuntimeState(DateTimeOffset? nextCheckAt)
    {
        _diagnostics = _diagnostics with { IsRunning = _isRunning, StartedAt = _startedAt, NextCheckAt = nextCheckAt };
    }

    private ReminderNotification? CreateReminderNotification(CalendarEvent calendarEvent, DateTimeOffset now)
    {
        if (calendarEvent.ReminderMinutesBeforeStart is not int reminderMinutes)
        {
            return null;
        }

        return CreateReminderNotification(calendarEvent, now, reminderMinutes);
    }

    private ReminderNotification CreateTodoReminderNotification(CalendarEvent calendarEvent)
    {
        var occurrenceStart = calendarEvent.OriginalStart ?? calendarEvent.Start;
        return new ReminderNotification(
            TodoReminderPolicy.BuildOccurrenceKey(calendarEvent),
            calendarEvent.Id,
            calendarEvent.Title,
            calendarEvent.DateDisplayText,
            ReminderSchedulePolicy.GetTodoReminderTime(calendarEvent.Start.Date, _timeProvider.LocalTimeZone),
            calendarEvent.Start,
            occurrenceStart,
            calendarEvent.CalendarId,
            true);
    }

    private ReminderNotification? CreateReminderNotification(CalendarEvent calendarEvent, DateTimeOffset now, int reminderMinutes)
    {
        var remindAt = ReminderSchedulePolicy.GetEventReminderTime(
            calendarEvent.Start, calendarEvent.IsAllDay, reminderMinutes, _timeProvider.LocalTimeZone);
        var occurrenceStart = calendarEvent.OriginalStart ?? calendarEvent.Start;

        return new ReminderNotification(
            BuildOccurrenceKey(calendarEvent, reminderMinutes),
            calendarEvent.Id,
            calendarEvent.Title,
            calendarEvent.DateDisplayText,
            remindAt,
            calendarEvent.Start,
            occurrenceStart,
            calendarEvent.CalendarId,
            calendarEvent.IsTodoLike);
    }

    internal static bool IsPastForReminder(CalendarEvent calendarEvent, DateTimeOffset current, int reminderMinutes)
    {
        return ReminderSchedulePolicy.IsPast(calendarEvent.Start, calendarEvent.End, calendarEvent.IsAllDay,
            current, reminderMinutes, TimeSpan.FromTicks(CheckInterval.Ticks * 2));
    }

    private static bool IsDue(
        ReminderNotification notification,
        DateTimeOffset current,
        Dictionary<string, string> fired,
        Dictionary<string, string> snoozed)
    {
        if (snoozed.TryGetValue(notification.OccurrenceKey, out var snoozeValue)
            && DateTimeOffset.TryParse(snoozeValue, out var snoozeUntil))
        {
            return snoozeUntil <= current;
        }

        return notification.RemindAt <= current && !fired.ContainsKey(notification.OccurrenceKey);
    }

    private static string BuildOccurrenceKey(CalendarEvent calendarEvent, int reminderMinutes)
    {
        var anchor = calendarEvent.OriginalStart ?? calendarEvent.Start;
        var seriesKey = calendarEvent.RecurringParentId
            ?? calendarEvent.RecurringEventId
            ?? calendarEvent.Id;
        return $"{seriesKey}:{anchor.UtcTicks}:{reminderMinutes}";
    }

    private async Task<Dictionary<string, string>> LoadFiredStateAsync()
    {
        return await LoadStringDictionaryAsync(ReminderStateKey);
    }

    private async Task<Dictionary<string, ReminderDeliveryAttempt>> LoadDeliveryAttemptsAsync()
    {
        var json = await _repository.LoadSettingValueAsync(ReminderAttemptsKey);
        if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, ReminderDeliveryAttempt>(StringComparer.Ordinal);
        try
        {
            var attempts = JsonSerializer.Deserialize<Dictionary<string, ReminderDeliveryAttempt>>(json);
            if (attempts is null)
            {
                throw new InvalidDataException("通知送達台帳がJSON nullのため、自動通知を保留しました。");
            }

            ReminderDeliveryLedger.Validate(attempts);
            foreach (var (key, attempt) in attempts.ToArray())
            {
                if (attempt.LastError is not null)
                    attempts[key] = attempt with { LastError = ReminderDiagnosticText.SanitizePersistedError(attempt.LastError) };
            }

            return attempts;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            // A corrupt delivery ledger must fail closed. Treating it as empty could resend
            // a notification whose previous external delivery result is unknown.
            throw new InvalidDataException("通知送達台帳を読み取れないため、自動通知を保留しました。", exception);
        }
    }

    private Task SaveDeliveryAttemptsAsync(Dictionary<string, ReminderDeliveryAttempt> attempts) =>
        _repository.SaveSettingValueAsync(ReminderAttemptsKey,
            attempts.Count == 0 ? null : JsonSerializer.Serialize(attempts));

    private static ReminderDeliveryAttempt CreateDeliveryAttempt(
        CalendarEvent sourceEvent,
        ReminderNotification notification,
        DateTimeOffset now) => new(
            notification.OccurrenceKey,
            notification.EventId,
            sourceEvent.IsGeneratedOccurrence ? sourceEvent.RecurringParentId ?? sourceEvent.Id : sourceEvent.Id,
            sourceEvent.UpdatedAt.UtcTicks,
            notification.Title,
            notification.DateDisplayText,
            notification.RemindAt,
            notification.EventStart,
            notification.OccurrenceStart,
            sourceEvent.ReminderMinutesBeforeStart,
            notification.CalendarId,
            notification.IsTodoLike,
            ReminderDeliveryAttemptState.InFlight,
            1,
            now,
            null);

    private async Task SaveFiredStateAsync(Dictionary<string, string> fired)
    {
        await SaveStringDictionaryAsync(ReminderStateKey, fired);
    }

    private async Task<Dictionary<string, string>> LoadSnoozeStateAsync()
    {
        return await LoadStringDictionaryAsync(ReminderSnoozeKey);
    }

    private async Task SaveSnoozeStateAsync(Dictionary<string, string> snoozed)
    {
        await SaveStringDictionaryAsync(ReminderSnoozeKey, snoozed);
    }

    private async Task<Dictionary<string, string>> LoadStringDictionaryAsync(string key)
    {
        var json = await _repository.LoadSettingValueAsync(key);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            Debug.WriteLine("通知状態の保存データを読み取れません。");
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private async Task SaveStringDictionaryAsync(string key, Dictionary<string, string> values)
    {
        var json = values.Count == 0 ? null : JsonSerializer.Serialize(values);
        await _repository.SaveSettingValueAsync(key, json);
    }

    private async Task AddHistoryAsync(
        ReminderNotification notification,
        DateTimeOffset notifiedAt,
        DateTimeOffset? snoozedUntil,
        bool deliverySucceeded,
        string? deliveryMethod,
        bool usedMessageBoxFallback,
        MessageBoxNotificationRole messageBoxRole,
        bool toastVerified,
        string? toastStatus,
        ReminderSoundStatus soundStatus,
        string? soundError,
        string? deliveryError)
    {
        var history = (await LoadHistoryAsync()).ToList();
        if (!deliverySucceeded
            && history.FirstOrDefault(item =>
                !item.DeliverySucceeded
                && string.Equals(item.OccurrenceKey, notification.OccurrenceKey, StringComparison.Ordinal)
                && notifiedAt - (item.LastFailedAt ?? item.NotifiedAt) <= FailureAggregationWindow) is { } existingFailure)
        {
            existingFailure.FailureCount = Math.Max(1, existingFailure.FailureCount) + 1;
            existingFailure.LastFailedAt = notifiedAt;
            existingFailure.DeliveryMethod = deliveryMethod;
            existingFailure.UsedMessageBoxFallback = usedMessageBoxFallback;
            existingFailure.MessageBoxRole = messageBoxRole;
            existingFailure.ToastVerified = toastVerified;
            existingFailure.ToastStatus = toastStatus;
            existingFailure.SoundStatus = soundStatus;
            existingFailure.SoundError = soundError;
            existingFailure.DeliveryError = deliveryError;
            existingFailure.SnoozedUntil = snoozedUntil;
            await SaveHistoryAsync(history.Take(MaxHistoryCount).ToList());
            return;
        }

        history.Insert(0, new ReminderHistoryItem
        {
            OccurrenceKey = notification.OccurrenceKey,
            EventId = notification.EventId,
            Title = notification.Title,
            DateDisplayText = notification.DateDisplayText,
            NotifiedAt = notifiedAt,
            RemindAt = notification.RemindAt,
            EventStart = notification.EventStart,
            OccurrenceStart = notification.OccurrenceStart,
            CalendarId = notification.CalendarId,
            IsTodoLike = notification.IsTodoLike,
            SnoozedUntil = snoozedUntil,
            DeliverySucceeded = deliverySucceeded,
            DeliveryMethod = deliveryMethod,
            UsedMessageBoxFallback = usedMessageBoxFallback,
            MessageBoxRole = messageBoxRole,
            ToastVerified = toastVerified,
            ToastStatus = toastStatus,
            SoundStatus = soundStatus,
            SoundError = soundError,
            DeliveryError = deliveryError,
            FailureCount = deliverySucceeded ? 0 : 1,
            LastFailedAt = deliverySucceeded ? null : notifiedAt
        });

        await SaveHistoryAsync(history.Take(MaxHistoryCount).ToList());
    }

    private async Task SaveHistoryAsync(IReadOnlyList<ReminderHistoryItem> history)
    {
        var json = history.Count == 0 ? null : JsonSerializer.Serialize(history);
        await _repository.SaveSettingValueAsync(ReminderHistoryKey, json);
    }

    private static void PruneCompletedSnoozes(
        IReadOnlyDictionary<string, string> fired,
        Dictionary<string, string> snoozed)
    {
        foreach (var key in snoozed
                     .Where(pair =>
                         DateTimeOffset.TryParse(pair.Value, out var snoozedUntil)
                         && fired.TryGetValue(pair.Key, out var firedValue)
                         && DateTimeOffset.TryParse(firedValue, out var firedAt)
                         && firedAt >= snoozedUntil)
                     .Select(pair => pair.Key)
                     .ToArray())
        {
            snoozed.Remove(key);
        }
    }

    private static void PruneFiredState(Dictionary<string, string> fired, DateTimeOffset now)
    {
        var cutoff = now.AddDays(-60);
        foreach (var key in fired
                     .Where(pair => DateTimeOffset.TryParse(pair.Value, out var firedAt) && firedAt < cutoff)
                     .Select(pair => pair.Key)
                     .ToArray())
        {
            fired.Remove(key);
        }
    }

    private static void PruneSnoozeState(Dictionary<string, string> snoozed, DateTimeOffset cutoff)
    {
        foreach (var key in snoozed
                     .Where(pair => DateTimeOffset.TryParse(pair.Value, out var snoozedUntil) && snoozedUntil < cutoff)
                     .Select(pair => pair.Key)
                     .ToArray())
        {
            snoozed.Remove(key);
        }
    }
}

public sealed record ReminderNotification(
    string OccurrenceKey,
    string EventId,
    string Title,
    string DateDisplayText,
    DateTimeOffset RemindAt,
    DateTimeOffset EventStart,
    DateTimeOffset OccurrenceStart,
    string CalendarId,
    bool IsTodoLike);

public sealed record ReminderTestNotificationResult(
    bool Succeeded,
    string? DeliveryMethod,
    bool UsedMessageBoxFallback,
    MessageBoxNotificationRole MessageBoxRole,
    bool ToastVerified,
    string? ToastStatus,
    ReminderSoundStatus SoundStatus,
    string? SoundError,
    string? ErrorMessage);

internal sealed record ReminderDeliveryResult(
    bool Succeeded,
    string? DeliveryMethod,
    string? ErrorMessage,
    bool UsedMessageBoxFallback,
    MessageBoxNotificationRole MessageBoxRole,
    bool ToastVerified,
    string? ToastStatus,
    ReminderSoundStatus SoundStatus,
    string? SoundError)
{
    public static ReminderDeliveryResult Success(string? deliveryMethod, bool usedMessageBoxFallback, MessageBoxNotificationRole messageBoxRole, bool toastVerified, string? toastStatus, ReminderSoundStatus soundStatus, string? soundError) =>
        new(true, deliveryMethod, null, usedMessageBoxFallback, messageBoxRole, toastVerified, toastStatus, soundStatus, soundError);

    public static ReminderDeliveryResult Failure(
        string? deliveryMethod,
        string? errorMessage,
        bool usedMessageBoxFallback = false,
        MessageBoxNotificationRole messageBoxRole = MessageBoxNotificationRole.None,
        bool toastVerified = false,
        string? toastStatus = null,
        ReminderSoundStatus soundStatus = ReminderSoundStatus.NotConfigured,
        string? soundError = null) =>
        new(false, deliveryMethod, errorMessage, usedMessageBoxFallback, messageBoxRole, toastVerified, toastStatus, soundStatus, soundError);
}
