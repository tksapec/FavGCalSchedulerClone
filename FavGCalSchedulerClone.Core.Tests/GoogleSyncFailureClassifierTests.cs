using System.Net;
using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class GoogleSyncFailureClassifierTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, null, "RemoteList", "AuthenticationRequired", false)]
    [InlineData(HttpStatusCode.Forbidden, "rateLimitExceeded", "RemoteList", "RateLimited", true)]
    [InlineData(HttpStatusCode.Forbidden, "userRateLimitExceeded", "RemoteList", "RateLimited", true)]
    [InlineData(HttpStatusCode.Forbidden, "quotaExceeded", "RemoteList", "RateLimited", true)]
    [InlineData(HttpStatusCode.Forbidden, "dailyLimitExceeded", "RemoteList", "RateLimited", true)]
    [InlineData(HttpStatusCode.Forbidden, "calendarPermissionDenied", "RemoteList", "PermissionDenied", false)]
    [InlineData(HttpStatusCode.TooManyRequests, null, "RemoteList", "RateLimited", true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, "作成", "RequestOutcomeUnknown", false)]
    [InlineData(HttpStatusCode.InternalServerError, null, "RemoteList", "TransientRemoteFailure", true)]
    [InlineData(HttpStatusCode.BadGateway, null, "RemoteList", "TransientRemoteFailure", true)]
    [InlineData(HttpStatusCode.GatewayTimeout, null, "RemoteList", "TransientRemoteFailure", true)]
    [InlineData(HttpStatusCode.RequestTimeout, null, "RemoteList", "TransientRemoteFailure", true)]
    [InlineData(HttpStatusCode.NotFound, null, "RemoteList", "RemoteNotFound", false)]
    [InlineData(HttpStatusCode.Conflict, null, "RemoteList", "RemoteConflict", false)]
    [InlineData(HttpStatusCode.Gone, null, "RemoteList", "SyncTokenExpired", false)]
    [InlineData(HttpStatusCode.PreconditionFailed, null, "RemoteList", "PreconditionFailed", false)]
    public void Classify_UsesStatusAndStructuredReasonWithoutExposingServerText(
        HttpStatusCode status, string? reason, string operation, string expectedCategory, bool safeToRetry)
    {
        var guidance = GoogleSyncFailureClassifier.Classify(status,
            reason is null ? [] : [reason], new InvalidOperationException("private server payload"), operation);

        Assert.Equal(expectedCategory, guidance.Category);
        Assert.Equal(safeToRetry, guidance.SafeToRetry);
        Assert.DoesNotContain("private server payload", guidance.Message, StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(reason))
            Assert.DoesNotContain(reason, guidance.Message, StringComparison.Ordinal);
        if (status is HttpStatusCode.TooManyRequests || (status == HttpStatusCode.Forbidden && safeToRetry))
        {
            Assert.Contains("待機時間は取得できませんでした", guidance.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Classify_TransportFailureIsSafeOnlyForReadsAndCancellationNeverSuggestsBlindRetry()
    {
        var readFailure = GoogleSyncFailureClassifier.Classify(null, [], new HttpRequestException("secret"), "RemoteList");
        var createFailure = GoogleSyncFailureClassifier.Classify(null, [], new TimeoutException("secret"), "作成");
        var sdkTimeout = GoogleSyncFailureClassifier.Classify(null, [], new TaskCanceledException("secret"), "作成");
        var cancelled = GoogleSyncFailureClassifier.Classify(null, [], new OperationCanceledException("secret"), "更新");

        Assert.Equal("TransientRemoteFailure", readFailure.Category);
        Assert.True(readFailure.SafeToRetry);
        Assert.Equal("RequestOutcomeUnknown", createFailure.Category);
        Assert.False(createFailure.SafeToRetry);
        Assert.Contains("安定ID", createFailure.Message, StringComparison.Ordinal);
        Assert.Equal("RequestOutcomeUnknown", sdkTimeout.Category);
        Assert.False(sdkTimeout.SafeToRetry);
        Assert.Equal("RequestOutcomeUnknown", cancelled.Category);
        Assert.False(cancelled.SafeToRetry);
    }
}
