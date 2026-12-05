using System.Text.Json;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Tests;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class LegacySyncDiagnosticsPrivacyTests
{
    [Fact]
    public async Task LoadDiagnosticsAsync_SanitizesLegacyFreeFormMessagesAndRetainsFailureCategory()
    {
        using var directory = new TestTempDirectory("legacy-sync-diagnostics-privacy");
        var repository = new CalendarRepository(Path.Combine(directory.RootPath, "calendar.db"));
        await repository.InitializeAsync();

        const string sentinel = "PRIVATE_SYNC_SENTINEL oauth_token token=secret client_secret=secret title=private body=private person@example.test /home/person/client_secret.json";
        var started = DateTimeOffset.UtcNow.AddMinutes(-2);
        var last = new SyncResult(0, 0, 0, 0, 1, 0, 0, started, started.AddSeconds(1), sentinel);
        var history = new[]
        {
            last,
            new SyncResult(0, 0, 0, 0, 0, 0, 0, started.AddMinutes(-2), started.AddMinutes(-1), "old raw exception: " + sentinel)
        };
        SyncFailureDiagnostic Failure(string category) => new(
            started, "PRIVATE_EVENT_TITLE_SENTINEL", started, "work", "", "google-1",
            "Push", "Event", sentinel, "500", sentinel, sentinel,
            PageToken: sentinel,
            FailureCategory: category);
        var failures = new[]
        {
            Failure("RequestOutcomeUnknown"),
            Failure("ReminderMetadataRefresh"),
            Failure("TodoReminderCleanup")
        };

        await repository.SaveSettingValueAsync("sync:last-result", JsonSerializer.Serialize(last));
        await repository.SaveSettingValueAsync("sync:history", JsonSerializer.Serialize(history));
        await repository.SaveSettingValueAsync("sync:last-failures", JsonSerializer.Serialize(failures));

        var diagnostics = await new GoogleCalendarSyncEngine(repository, new UnexpectedGoogleCalendarApi())
            .LoadDiagnosticsAsync(new AppSettings { ActiveCalendarId = "work", VisibleCalendarIds = ["work"] });

        Assert.NotNull(diagnostics.LastResult);
        Assert.Contains("失敗 1", diagnostics.LastResult!.Message, StringComparison.Ordinal);
        AssertSensitiveFragmentsAbsent(diagnostics.LastResult.Message);
        Assert.Equal(2, diagnostics.History.Count);
        Assert.All(diagnostics.History, item => AssertSensitiveFragmentsAbsent(item.Message));

        Assert.Equal(3, diagnostics.Failures.Count);
        foreach (var loadedFailure in diagnostics.Failures)
        {
            Assert.Equal("(予定内容は診断に記録しません)", loadedFailure.Title);
            Assert.Null(loadedFailure.GoogleErrorMessage);
            Assert.Null(loadedFailure.PageToken);
            AssertSensitiveFragmentsAbsent(loadedFailure.FailureReason);
            Assert.Null(loadedFailure.ExceptionMessage);
        }

        var byCategory = diagnostics.Failures.ToDictionary(item => item.FailureCategory ?? string.Empty, StringComparer.Ordinal);
        Assert.Contains("応答を確認できません", byCategory["RequestOutcomeUnknown"].FailureReason, StringComparison.Ordinal);
        Assert.Contains("通知設定を再取得", byCategory["ReminderMetadataRefresh"].FailureReason, StringComparison.Ordinal);
        Assert.Contains("ToDoのGoogle通知を削除", byCategory["TodoReminderCleanup"].FailureReason, StringComparison.Ordinal);
    }

    private static void AssertSensitiveFragmentsAbsent(string? text)
    {
        Assert.NotNull(text);
        foreach (var fragment in new[]
        {
            "PRIVATE_SYNC_SENTINEL", "oauth_token", "token=secret", "client_secret=secret",
            "title=private", "body=private", "person@example.test", "/home/person/client_secret.json"
        })
        {
            Assert.DoesNotContain(fragment, text!, StringComparison.Ordinal);
        }
    }

    private sealed class UnexpectedGoogleCalendarApi : IGoogleCalendarApi
    {
        public Task<IGoogleCalendarClient> CreateClientAsync(string clientJsonPath, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Diagnostics loading must remain offline.");

        public Task ClearTokensAsync() => Task.CompletedTask;

        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Diagnostics loading must remain offline.");
    }
}
