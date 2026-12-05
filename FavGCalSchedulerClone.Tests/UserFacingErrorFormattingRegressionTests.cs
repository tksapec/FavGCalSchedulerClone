using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Application.Services;

namespace FavGCalSchedulerClone.Tests;

public sealed class UserFacingErrorFormattingRegressionTests
{
    [Fact]
    public void BindingFailurePreservesConfirmationCategoryButDoesNotExposeInnerDetails()
    {
        const string secret = "client_secret=private token=private email=user@example.com";
        var exception = new GoogleCalendarBindingException(
            GoogleCalendarBindingIssue.ReconfirmationRequired,
            innerException: new IOException(secret));

        var message = AppUserFacingErrorText.Format(exception, UserFacingErrorOperation.GoogleWrite);

        Assert.Contains("再確認", message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, message, StringComparison.Ordinal);
        Assert.DoesNotContain("client_secret=private", message, StringComparison.Ordinal);
        Assert.DoesNotContain("token=private", message, StringComparison.Ordinal);
        Assert.DoesNotContain("user@example.com", message, StringComparison.Ordinal);
    }

    [Fact]
    public void RestoreRollbackFailureKeepsRestartProhibitionWithoutRevealingPaths()
    {
        const string privatePath = "/home/private/calendar.db";
        var exception = new BackupRestoreRecoveryException(
            privatePath,
            [privatePath + ".recovery"],
            new IOException("restore failure " + privatePath),
            [new IOException("rollback failure token=private")]);

        var message = AppUserFacingErrorText.Format(exception, UserFacingErrorOperation.Restore);

        Assert.Contains("再起動せず", message, StringComparison.Ordinal);
        Assert.Contains("同期を行わない", message, StringComparison.Ordinal);
        Assert.DoesNotContain(privatePath, message, StringComparison.Ordinal);
        Assert.DoesNotContain("calendar.db.recovery", message, StringComparison.Ordinal);
        Assert.DoesNotContain("token=private", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ImportAnalysisFailureDoesNotMasqueradeAsSettingsFailure()
    {
        const string secret = "/private/source/path";
        var exception = new IOException(secret);

        var importMessage = AppUserFacingErrorText.Format(exception, UserFacingErrorOperation.Import);
        var settingsMessage = AppUserFacingErrorText.Format(exception, UserFacingErrorOperation.Settings);

        Assert.Contains("データを取り込めませんでした", importMessage, StringComparison.Ordinal);
        Assert.Contains("設定を保存または適用できません", settingsMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, importMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangedImportSnapshotPreservesWhetherGoogleVerificationCompleted(bool verified)
    {
        const string secret = "/home/private/source.favcal title=private";
        var exception = new FavGCalImportSourceChangedException(secret, new IOException(secret))
        {
            GoogleCalendarVerificationCompleted = verified
        };

        var message = AppUserFacingErrorText.Format(exception, UserFacingErrorOperation.Import);

        Assert.Contains("再解析", message, StringComparison.Ordinal);
        Assert.Equal(verified, message.Contains("照合処理は実行されました", StringComparison.Ordinal));
        Assert.Equal(verified, message.Contains("ローカルDBに反映済みの可能性", StringComparison.Ordinal));
        Assert.DoesNotContain(secret, message, StringComparison.Ordinal);
        Assert.DoesNotContain("/private/source/path", message, StringComparison.Ordinal);
        Assert.DoesNotContain("title=private", message, StringComparison.Ordinal);
    }
}
