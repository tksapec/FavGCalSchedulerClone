using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class SyncDiagnosticExportFormatterTests
{
    [Fact]
    public void FormatShareSafeCsv_OmitsIdentifiersTitlesTokensAndFreeformErrors()
    {
        var diagnostics = CreateDiagnostics();

        var text = SyncDiagnosticExportFormatter.FormatShareSafeCsv(diagnostics);

        Assert.Contains("Record,Category,Operation,State,Date,HttpStatus,Count", text);
        Assert.Contains("\"予定\",\"Update\",\"OutcomeUnknown\"", text);
        Assert.DoesNotContain("PERSONAL_TITLE_SENTINEL", text);
        Assert.DoesNotContain("LOCAL_ID_SENTINEL", text);
        Assert.DoesNotContain("CALENDAR_ID_SENTINEL", text);
        Assert.DoesNotContain("GOOGLE_ID_SENTINEL", text);
        Assert.DoesNotContain("ACCESS_TOKEN_SENTINEL", text);
        Assert.DoesNotContain("PAGE_TOKEN_SENTINEL", text);
        Assert.DoesNotContain("PRIVATE_EXCEPTION_SENTINEL", text);
        Assert.DoesNotContain("PRIVATE_GOOGLE_ERROR_SENTINEL", text);
        Assert.DoesNotContain("PRIVATE_DIAGNOSTIC_SENTINEL", text);
        Assert.DoesNotContain("STABLE_REMOTE_ID_SENTINEL", text);
        Assert.DoesNotContain("PRIVATE_FAILURE_REASON_SENTINEL", text);
        Assert.DoesNotContain("PRIVATE_FAILURE_TITLE_SENTINEL", text);
        Assert.DoesNotContain("PRIVATE_RESULT_MESSAGE_SENTINEL", text);

        var log = SyncDiagnosticExportFormatter.FormatShareSafeLog(diagnostics);
        Assert.Contains("DirtyCount=1", log);
        Assert.DoesNotContain("PERSONAL_TITLE_SENTINEL", log);
        Assert.DoesNotContain("ACCESS_TOKEN_SENTINEL", log);
        Assert.DoesNotContain("PAGE_TOKEN_SENTINEL", log);
        Assert.DoesNotContain("PRIVATE_EXCEPTION_SENTINEL", log);
        Assert.DoesNotContain("PRIVATE_GOOGLE_ERROR_SENTINEL", log);
        Assert.DoesNotContain("PRIVATE_DIAGNOSTIC_SENTINEL", log);
        Assert.DoesNotContain("STABLE_REMOTE_ID_SENTINEL", log);
        Assert.DoesNotContain("PRIVATE_FAILURE_REASON_SENTINEL", log);
        Assert.DoesNotContain("PRIVATE_FAILURE_TITLE_SENTINEL", log);
        Assert.DoesNotContain("PRIVATE_RESULT_MESSAGE_SENTINEL", log);
    }

    [Fact]
    public void FormatPersonalCsv_ContainsEventIdentityButNeverExportsCredentialsOrRawErrorText()
    {
        var diagnostics = CreateDiagnostics();

        var text = SyncDiagnosticExportFormatter.FormatPersonalCsv(diagnostics);

        Assert.Contains("PERSONAL_TITLE_SENTINEL", text);
        Assert.Contains("LOCAL_ID_SENTINEL", text);
        Assert.Contains("CALENDAR_ID_SENTINEL", text);
        Assert.Contains("GOOGLE_ID_SENTINEL", text);
        Assert.Contains("PRIVATE_FAILURE_TITLE_SENTINEL", text);
        Assert.DoesNotContain("ACCESS_TOKEN_SENTINEL", text);
        Assert.DoesNotContain("PAGE_TOKEN_SENTINEL", text);
        Assert.DoesNotContain("PRIVATE_EXCEPTION_SENTINEL", text);
        Assert.DoesNotContain("PRIVATE_GOOGLE_ERROR_SENTINEL", text);
        Assert.DoesNotContain("PRIVATE_DIAGNOSTIC_SENTINEL", text);
        Assert.DoesNotContain("STABLE_REMOTE_ID_SENTINEL", text);
        Assert.DoesNotContain("PRIVATE_FAILURE_REASON_SENTINEL", text);
        Assert.DoesNotContain("PRIVATE_RESULT_MESSAGE_SENTINEL", text);
    }

    private static SyncDiagnosticsSnapshot CreateDiagnostics()
    {
        var now = new DateTimeOffset(2026, 12, 2, 10, 11, 12, TimeSpan.Zero);
        var dirty = new SyncDirtyItem("LOCAL_ID_SENTINEL", "予定", "CALENDAR_ID_SENTINEL", now,
            "PERSONAL_TITLE_SENTINEL", "更新", "GOOGLE_ID_SENTINEL", now, "private reason",
            "PRIVATE_EXCEPTION_SENTINEL\n=HYPERLINK(\"ACCESS_TOKEN_SENTINEL\")", null,
            "OutcomeUnknown", "PRIVATE_DIAGNOSTIC_SENTINEL", "STABLE_REMOTE_ID_SENTINEL");
        var failure = new SyncFailureDiagnostic(now, "PRIVATE_FAILURE_TITLE_SENTINEL", now,
            "CALENDAR_ID_SENTINEL", "LOCAL_ID_SENTINEL", "GOOGLE_ID_SENTINEL", "Update", "予定",
            "PRIVATE_FAILURE_REASON_SENTINEL", "503", "PRIVATE_GOOGLE_ERROR_SENTINEL",
            "PRIVATE_EXCEPTION_SENTINEL", PageToken: "PAGE_TOKEN_SENTINEL");
        return new SyncDiagnosticsSnapshot(SyncResult.Empty("PRIVATE_RESULT_MESSAGE_SENTINEL"), [], [], 1, [dirty], [failure]);
    }
}
