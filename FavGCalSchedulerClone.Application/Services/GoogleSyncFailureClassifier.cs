using System.Net;
using Google;

namespace FavGCalSchedulerClone.App.Services;

public sealed record GoogleSyncFailureGuidance(string Category, string Message, bool SafeToRetry);

/// <summary>Maps Google API and transport failures to fixed, non-sensitive user guidance.</summary>
public static class GoogleSyncFailureClassifier
{
    public static GoogleSyncFailureGuidance Classify(Exception? exception, string operation)
    {
        var googleException = exception as GoogleApiException;
        var status = googleException?.HttpStatusCode;
        var reasons = googleException?.Error?.Errors?
            .Select(item => item.Reason)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .ToArray() ?? [];
        return Classify(status, reasons, exception, operation);
    }

    public static GoogleSyncFailureGuidance Classify(
        HttpStatusCode? status,
        IReadOnlyCollection<string>? googleErrorReasons,
        Exception? exception,
        string operation)
    {
        var reasons = googleErrorReasons ?? [];
        var isCreate = operation.Contains("作成", StringComparison.Ordinal)
            || operation.Contains("Create", StringComparison.OrdinalIgnoreCase)
            || operation.Contains("Insert", StringComparison.OrdinalIgnoreCase);
        var isWrite = isCreate
            || operation.Contains("更新", StringComparison.Ordinal)
            || operation.Contains("削除", StringComparison.Ordinal)
            || operation.Contains("Push", StringComparison.OrdinalIgnoreCase)
            || operation.Contains("Cleanup", StringComparison.OrdinalIgnoreCase)
            || operation.Contains("Merge", StringComparison.OrdinalIgnoreCase);

        if (exception is OperationCanceledException cancellationException
            && cancellationException.CancellationToken.IsCancellationRequested)
        {
            return isWrite
                ? new("RequestOutcomeUnknown", "操作がキャンセルされました。Google側へ反映済みの可能性があるため、予定の内容を保持し、状態を確認してから復旧してください。", false)
                : new("Cancelled", "通信がキャンセルされました。必要な場合は後から再実行してください。", false);
        }

        if (exception is OperationCanceledException and not TaskCanceledException)
        {
            return isWrite
                ? new("RequestOutcomeUnknown", "通信が中断されました。予定の内容を保持しています。Google側の状態を確認してから復旧してください。", false)
                : new("Cancelled", "通信がキャンセルされました。必要な場合は後から再実行してください。", false);
        }

        if (status == HttpStatusCode.Unauthorized)
            return new("AuthenticationRequired", "Googleの認証を確認してください。認証状態を確認した後に再実行してください。", false);

        if (status == HttpStatusCode.Forbidden)
        {
            if (reasons.Any(IsRateLimitReason))
                return new("RateLimited", "Google APIの利用制限に達しました。時間を置いてから再実行してください。待機時間は取得できませんでした。", true);
            return new("PermissionDenied", "Google Calendarへのアクセス権限を確認してください。権限を確認するまで再試行しないでください。", false);
        }

        if (status == HttpStatusCode.TooManyRequests)
            return new("RateLimited", "Google APIの利用制限に達しました。時間を置いてから再実行してください。待機時間は取得できませんでした。", true);

        if (status == HttpStatusCode.NotFound)
            return new("RemoteNotFound", "Google側の予定が見つかりません。別の予定として自動登録せず、同期センターで状態を確認してください。", false);

        if (status == HttpStatusCode.Conflict)
            return new("RemoteConflict", "Google側で同じ識別子が使われています。同期センターで予定とmarkerを確認してから復旧してください。", false);

        if (status == HttpStatusCode.Gone)
            return new("SyncTokenExpired", "差分同期のtokenが期限切れです。通常の全件再取得を完了してから同期を続けてください。", false);

        if (status == HttpStatusCode.PreconditionFailed)
            return new("PreconditionFailed", "Google側の予定が同期計画後に変更されました。再取得して競合内容を確認してください。", false);

        if (status is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
            return new("InvalidRequest", "Google Calendarが要求を受け付けませんでした。予定を変更せず、入力内容を確認してください。", false);

        if ((status is HttpStatusCode.RequestTimeout or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
            || IsTransportFailure(exception))
        {
            return isWrite
                ? new("RequestOutcomeUnknown", isCreate
                    ? "予定登録の応答を確認できませんでした。新しいIDで再登録せず、同期センターで同じ安定IDの状態を照合してください。"
                    : "Google側の応答を確認できませんでした。変更内容を保持し、Google側を再取得してから再実行してください。", false)
                : new("TransientRemoteFailure", "Google Calendarが一時的に応答しません。少し時間を置いて再実行できます。", true);
        }

        return new("UnknownRemoteFailure", "Google Calendarとの同期に失敗しました。ローカル変更は保持されています。同期センターで状態を確認してください。", false);
    }

    private static bool IsRateLimitReason(string reason) => reason is
        "rateLimitExceeded" or "userRateLimitExceeded" or "quotaExceeded" or "dailyLimitExceeded";

    private static bool IsTransportFailure(Exception? exception) => exception is
        HttpRequestException or TimeoutException or TaskCanceledException;
}
