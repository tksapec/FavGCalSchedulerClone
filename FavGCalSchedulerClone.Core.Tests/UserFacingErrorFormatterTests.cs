using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class UserFacingErrorFormatterTests
{
    [Theory]
    [InlineData(UserFacingErrorOperation.General)]
    [InlineData(UserFacingErrorOperation.Backup)]
    [InlineData(UserFacingErrorOperation.Restore)]
    [InlineData(UserFacingErrorOperation.Import)]
    [InlineData(UserFacingErrorOperation.Export)]
    [InlineData(UserFacingErrorOperation.Settings)]
    [InlineData(UserFacingErrorOperation.DiagnosticsExport)]
    [InlineData(UserFacingErrorOperation.Startup)]
    [InlineData(UserFacingErrorOperation.ReminderStartup)]
    [InlineData(UserFacingErrorOperation.Shutdown)]
    [InlineData(UserFacingErrorOperation.Editor)]
    [InlineData(UserFacingErrorOperation.CalendarSelection)]
    public void UnknownExceptionNeverLeaksExceptionOrInnerExceptionText(UserFacingErrorOperation operation)
    {
        const string secret = "oauth_token client_secret=secret title=private body=private user@example.com /home/user/private.db\r\nforged";
        var exception = new InvalidOperationException(secret, new IOException(secret));

        var message = UserFacingErrorFormatter.Format(exception, operation);

        Assert.False(message.Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain("oauth_token", message, StringComparison.Ordinal);
        Assert.DoesNotContain("client_secret=secret", message, StringComparison.Ordinal);
        Assert.DoesNotContain("title=private", message, StringComparison.Ordinal);
        Assert.DoesNotContain("body=private", message, StringComparison.Ordinal);
        Assert.DoesNotContain("user@example.com", message, StringComparison.Ordinal);
        Assert.DoesNotContain("private.db", message, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", message, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", message, StringComparison.Ordinal);
    }

    [Fact]
    public void RestoreRecoveryMarkerKeepsFailClosedRecoveryGuidanceWithoutPaths()
    {
        var exception = new DatabaseRestoreRecoveryPendingException(
            "/home/private/calendar.db.restore-marker",
            ["/home/private/calendar.db.recovery"],
            "token=private /home/private/calendar.db.restore-marker");

        var message = UserFacingErrorFormatter.Format(exception, UserFacingErrorOperation.Restore);

        Assert.Contains("新規作成・移行・同期を停止", message, StringComparison.Ordinal);
        Assert.Contains("マーカーや復旧ファイルを削除せず", message, StringComparison.Ordinal);
        Assert.DoesNotContain("/home/private", message, StringComparison.Ordinal);
        Assert.DoesNotContain("token=private", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(UserFacingErrorOperation.GoogleRead)]
    [InlineData(UserFacingErrorOperation.GoogleWrite)]
    [InlineData(UserFacingErrorOperation.LocalSyncMutation)]
    public void RestoreRecoveryMarkerOverridesGoogleOperationGuidance(UserFacingErrorOperation operation)
    {
        var exception = new DatabaseRestoreRecoveryPendingException(
            "/private/calendar.db.restore-marker", [], "private path");

        var message = UserFacingErrorFormatter.Format(exception, operation);

        Assert.Contains("新規作成・移行・同期を停止", message, StringComparison.Ordinal);
        Assert.Contains("マーカーや復旧ファイルを削除せず", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Google", message, StringComparison.Ordinal);
        Assert.DoesNotContain("/private", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(UserFacingErrorOperation.GoogleRead)]
    [InlineData(UserFacingErrorOperation.GoogleWrite)]
    [InlineData(UserFacingErrorOperation.LocalSyncMutation)]
    public void RestoreInProgressOverridesGoogleOperationGuidance(UserFacingErrorOperation operation)
    {
        var message = UserFacingErrorFormatter.Format(
            new DatabaseRestoreInProgressException("/private/calendar.db", null), operation);

        Assert.Contains("復元中です", message, StringComparison.Ordinal);
        Assert.Contains("操作できません", message, StringComparison.Ordinal);
    }

    [Fact]
    public void GoogleWriteTimeoutKeepsOutcomeUnknownRecoveryGuidanceWithoutExceptionText()
    {
        const string secret = "request body=private title=private token=secret client_secret=private person@example.test /home/private/calendar.db";
        var exception = new TimeoutException(secret);

        var message = UserFacingErrorFormatter.Format(exception, UserFacingErrorOperation.GoogleWrite);

        Assert.Contains("応答を確認できませんでした", message, StringComparison.Ordinal);
        Assert.Contains("変更内容を保持", message, StringComparison.Ordinal);
        Assert.Contains("Google側を再取得", message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, message, StringComparison.Ordinal);
        Assert.DoesNotContain("body=private", message, StringComparison.Ordinal);
        Assert.DoesNotContain("title=private", message, StringComparison.Ordinal);
        Assert.DoesNotContain("token=secret", message, StringComparison.Ordinal);
        Assert.DoesNotContain("client_secret=private", message, StringComparison.Ordinal);
        Assert.DoesNotContain("person@example.test", message, StringComparison.Ordinal);
        Assert.DoesNotContain("/home/private/calendar.db", message, StringComparison.Ordinal);
    }

    [Fact]
    public void LocalSyncMutationDoesNotPromiseThatLocalChangesRemainDirty()
    {
        const string secret = "local db path=/home/private/calendar.db";
        var message = UserFacingErrorFormatter.Format(
            new IOException(secret), UserFacingErrorOperation.LocalSyncMutation);

        Assert.Contains("完了できたか確認できません", message, StringComparison.Ordinal);
        Assert.Contains("同じ操作を繰り返さない", message, StringComparison.Ordinal);
        Assert.DoesNotContain("未同期変更を保持", message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, message, StringComparison.Ordinal);
    }
}
