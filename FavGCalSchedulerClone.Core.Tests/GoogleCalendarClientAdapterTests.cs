using System.IO.Compression;
using System.Net;
using System.Text;
using FavGCalSchedulerClone.App.Services;
using Google.Apis.Calendar.v3;
using Google.Apis.Calendar.v3.Data;
using Google.Apis.Http;
using Google.Apis.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class GoogleCalendarClientAdapterTests
{
    [Fact]
    public async Task UpdateEventAsync_UsesGoogleSdkRequestWithConditionalHeaderAndBody()
    {
        var handler = new RecordingHandler();
        using var service = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientFactory = new FakeHttpClientFactory(handler)
        });
        var adapter = new GoogleCalendarClientAdapter(service);

        await adapter.UpdateEventAsync(
            "calendar@example.test",
            "event-1",
            new Event { Summary = "synthetic title" },
            CancellationToken.None,
            "\"etag-1\"");

        Assert.Equal(HttpMethod.Put, handler.Method);
        Assert.Contains("/calendar/v3/calendars/calendar%40example.test/events/event-1", handler.Uri!.AbsoluteUri);
        Assert.Equal("\"etag-1\"", handler.IfMatch);
        Assert.Contains("\"summary\":\"synthetic title\"", handler.Body);
    }

    private sealed class FakeHttpClientFactory(RecordingHandler handler) : IHttpClientFactory
    {
        public ConfigurableHttpClient CreateHttpClient(CreateHttpClientArgs args) =>
            new(new ConfigurableMessageHandler(handler));
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public Uri? Uri { get; private set; }
        public string? IfMatch { get; private set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Uri = request.RequestUri;
            IfMatch = request.Headers.TryGetValues("If-Match", out var values) ? values.Single() : null;
            if (request.Content is not null)
            {
                var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                if (request.Content.Headers.ContentEncoding.Contains("gzip", StringComparer.OrdinalIgnoreCase))
                {
                    await using var input = new MemoryStream(bytes);
                    await using var gzip = new GZipStream(input, CompressionMode.Decompress);
                    await using var output = new MemoryStream();
                    await gzip.CopyToAsync(output, cancellationToken);
                    bytes = output.ToArray();
                }
                Body = Encoding.UTF8.GetString(bytes);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"id\":\"event-1\",\"etag\":\"etag-2\",\"summary\":\"updated\"}", Encoding.UTF8, "application/json")
            };
        }
    }
}
