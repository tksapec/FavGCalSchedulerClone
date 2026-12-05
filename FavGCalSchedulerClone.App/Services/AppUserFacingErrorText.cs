using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.Application.Services;

namespace FavGCalSchedulerClone.App.Services;

internal static class AppUserFacingErrorText
{
    public static string Format(Exception? exception, UserFacingErrorOperation operation)
    {
        switch (exception)
        {
            case FavGCalImportSourceChangedException sourceChanged:
                return sourceChanged.GoogleCalendarVerificationCompleted
                    ? "Google予定の照合処理は実行されましたが、すべてのカレンダーで正常完了したとは限りません。移行元ファイルが解析後に変更されたため、ローカル取込は停止しました。移行元を再解析してください。照合で取得できたGoogle側の変更がローカルDBに反映済みの可能性があります。"
                    : "移行元ファイルが解析後に変更されたため、取込を停止しました。移行元を再解析してから確認してください。";
            case BackupRestoreRecoveryException:
                return "復元中に問題が発生し、元データへ完全には戻せませんでした。アプリを再起動せず、通常操作や同期を行わないでください。復旧マーカーと復旧ファイルを削除せず、手動で状態を確認してください。";
            default:
                return UserFacingErrorFormatter.Format(exception, operation);
        }
    }
}
