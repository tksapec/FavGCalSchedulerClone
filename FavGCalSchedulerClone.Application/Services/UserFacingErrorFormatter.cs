using FavGCalSchedulerClone.Core.Services;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.Application.Services;

public enum UserFacingErrorOperation
{
    General,
    Backup,
    Restore,
    Import,
    Export,
    Settings,
    DiagnosticsExport,
    Startup,
    ReminderStartup,
    Shutdown,
    Editor,
    CalendarSelection,
    GoogleRead,
    GoogleWrite,
    LocalSyncMutation,
    GooglePreview,
    ReminderRefresh
}

/// <summary>Creates fixed, non-sensitive UI messages without forwarding exception text.</summary>
public static class UserFacingErrorFormatter
{
    public static string Format(Exception? exception, UserFacingErrorOperation operation)
    {
        if (exception is GoogleCalendarBindingException binding)
        {
            return binding.Issue switch
            {
                GoogleCalendarBindingIssue.ConfirmationRequired => "このデータベースとGoogleアカウントの対応が未確認です。同期前に画面で確認してください。",
                GoogleCalendarBindingIssue.ReconfirmationRequired => "OAuth設定またはバックアップが変更されています。同じGoogleアカウントであることを再確認してください。",
                GoogleCalendarBindingIssue.Mismatch => "確認済みのGoogleアカウントと現在のアカウントが異なります。このデータベースからの同期を停止しました。",
                _ => "Googleのprimary calendarを確認できません。アカウント状態を確認するまで同期を停止してください。"
            };
        }

        // Restore markers are a data-protection state, not a Google API failure. They
        // must take precedence even when callers classify the surrounding operation
        // as a sync read/write or a local sync-center mutation.
        if (exception is DatabaseRestoreRecoveryPendingException)
        {
            return "前回のバックアップ復元が完了していません。データ保護のため、DBの新規作成・移行・同期を停止しました。復旧マーカーや復旧ファイルを削除せず、手動で状態を確認してください。";
        }

        if (exception is DatabaseRestoreInProgressException)
        {
            return "データベースのバックアップ復元中です。復元が完了するまで操作できません。";
        }

        if (operation is UserFacingErrorOperation.GoogleRead or UserFacingErrorOperation.GooglePreview
            or UserFacingErrorOperation.ReminderRefresh)
        {
            return GoogleSyncFailureClassifier.Classify(exception, "Pull").Message;
        }

        if (operation == UserFacingErrorOperation.GoogleWrite)
        {
            return GoogleSyncFailureClassifier.Classify(exception, "Push").Message;
        }

        if (operation == UserFacingErrorOperation.LocalSyncMutation)
        {
            return "同期センターのローカル操作を完了できたか確認できません。診断を再読み込みし、未同期状態や予定内容を確認するまで同じ操作を繰り返さないでください。";
        }

        if (exception is OperationCanceledException)
        {
            return "処理をキャンセルしました。保存済みかどうか不明な場合は、状態を確認してから操作してください。";
        }

        return operation switch
        {
            UserFacingErrorOperation.Backup => "バックアップを作成できませんでした。保存先と空き容量を確認してください。",
            UserFacingErrorOperation.Restore => "バックアップを復元できませんでした。データ保護のため同期などの操作を停止し、状態を確認してください。",
            UserFacingErrorOperation.Import => "データを取り込めませんでした。ファイル内容を確認し、必要に応じて再解析してください。",
            UserFacingErrorOperation.Export => "データを書き出せませんでした。保存先と空き容量を確認してください。",
            UserFacingErrorOperation.Settings => "設定を保存または適用できませんでした。入力内容を確認してください。",
            UserFacingErrorOperation.DiagnosticsExport => "診断情報を書き出せませんでした。保存先を確認してください。",
            UserFacingErrorOperation.Startup => "アプリの初期化に失敗しました。データ保護のため、通常操作を開始できません。",
            UserFacingErrorOperation.ReminderStartup => "通知監視を開始できませんでした。設定と通知サービスの状態を確認してください。",
            UserFacingErrorOperation.Shutdown => "終了処理を完了できませんでした。データ保護のため、アプリは終了していません。",
            UserFacingErrorOperation.Editor => "編集画面を開けませんでした。予定データは変更されていません。",
            UserFacingErrorOperation.CalendarSelection => "表示カレンダーを更新できませんでした。保存済みの選択状態を確認してください。",
            _ => "操作を完了できませんでした。詳細を含まないエラーです。状態を確認してから再試行してください。"
        };
    }
}
