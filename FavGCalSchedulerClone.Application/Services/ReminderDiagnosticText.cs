using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Text.Json;
using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Application.Services;

/// <summary>Produces fixed, actionable reminder diagnostics without persisting exception payloads or local paths.</summary>
public static class ReminderDiagnosticText
{
    private const string GenericLegacyError = "以前の通知エラー詳細は安全な分類ができないため非表示です。次回判定後に更新されます。";
    private const string GenericDeliveryError = "通知処理に失敗しました。通知設定を確認してください。";
    private const string GenericSoundFailure = "通知音を再生できませんでした。音声設定とファイル形式を確認してください。";
    private const string MissingSoundFile = "通知音ファイルが見つかりません。サウンド設定を確認してください。";

    private static readonly HashSet<string> KnownSafeErrors = new(StringComparer.Ordinal)
    {
        GenericLegacyError,
        GenericDeliveryError,
        GenericSoundFailure,
        MissingSoundFile,
        "通知方法が設定されていません。通知設定を確認してください。",
        "通知送達台帳がJSON nullのため、自動通知を保留しました。",
        "通知送達台帳を読み取れないため、自動通知を保留しました。",
        "通知送達台帳に不正な識別子、時刻、試行回数または状態があります。",
        "前回の通知処理が完了する前にアプリが終了しました。重複を避けるため自動再送していません。",
        "操作がキャンセルされました。通知結果を確認してから復旧してください。",
        "ローカルDBが使用中です。少し待ってから通知判定を再実行してください。",
        "ローカルDBが読み取り専用です。保存先のアクセス権を確認してください。",
        "ローカルDBの読み書きに失敗しました。保存先とディスク状態を確認してください。",
        "ローカルDBを読み取れません。データベースの状態を確認してください。",
        "ディスクの空き容量が不足しています。空き容量を確保してください。",
        "ローカルDBを開けません。保存先とアクセス権を確認してください。",
        "通知データへのアクセスが拒否されました。保存先のアクセス権を確認してください。",
        "通知データの読み書きに失敗しました。保存先とディスク状態を確認してください。",
        "通知データの形式を読み取れません。保存データの状態を確認してください。",
        "通知処理が時間内に完了しませんでした。通知状態を確認してください。"
    };

    public static string ForException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is InvalidDataException && IsKnownLedgerError(exception.Message)) return exception.Message;
        if (exception is DbException databaseException)
        {
            return databaseException.ErrorCode switch
            {
                5 or 6 => "ローカルDBが使用中です。少し待ってから通知判定を再実行してください。",
                8 => "ローカルDBが読み取り専用です。保存先のアクセス権を確認してください。",
                10 => "ローカルDBの読み書きに失敗しました。保存先とディスク状態を確認してください。",
                11 => "ローカルDBを読み取れません。データベースの状態を確認してください。",
                13 => "ディスクの空き容量が不足しています。空き容量を確保してください。",
                14 => "ローカルDBを開けません。保存先とアクセス権を確認してください。",
                _ => $"ローカルDB処理に失敗しました（コード {databaseException.ErrorCode.ToString(CultureInfo.InvariantCulture)}）。"
            };
        }

        if (exception is UnauthorizedAccessException)
            return "通知データへのアクセスが拒否されました。保存先のアクセス権を確認してください。";
        if (exception is IOException)
            return "通知データの読み書きに失敗しました。保存先とディスク状態を確認してください。";
        if (exception is JsonException or NotSupportedException)
            return "通知データの形式を読み取れません。保存データの状態を確認してください。";
        if (exception is TimeoutException)
            return "通知処理が時間内に完了しませんでした。通知状態を確認してください。";
        if (exception is OperationCanceledException)
            return "操作がキャンセルされました。通知結果を確認してから復旧してください。";
        return GenericDeliveryError;
    }

    public static string SanitizePersistedError(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        if (KnownSafeErrors.Contains(value)) return value;
        if (value.StartsWith("ローカルDB処理に失敗しました（コード ", StringComparison.Ordinal)
            && value.EndsWith("）。", StringComparison.Ordinal))
        {
            var code = value["ローカルDB処理に失敗しました（コード ".Length..^2];
            if (int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return value;
        }

        return GenericLegacyError;
    }

    public static string? SanitizeToastStatus(string? value) => value switch
    {
        null => null,
        "Ready" => "Ready",
        "トースト通知未確認" => "トースト通知未確認",
        _ => "状態の詳細は安全な分類ができないため省略しました。"
    };

    public static string? SanitizeSoundError(ReminderSoundStatus status) => status switch
    {
        ReminderSoundStatus.MissingFile => MissingSoundFile,
        ReminderSoundStatus.Failed => GenericSoundFailure,
        _ => null
    };

    private static bool IsKnownLedgerError(string message) => KnownSafeErrors.Contains(message)
        && message.StartsWith("通知送達台帳", StringComparison.Ordinal);
}
