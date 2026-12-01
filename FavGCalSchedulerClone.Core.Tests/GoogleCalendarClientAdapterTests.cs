using System.IO.Compression;
using System.Net;
using System.Text;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.Models;
using Google;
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

    [Fact]
    public async Task InsertAndRecoveryGet_UseStableIdPrivateMarkerAndReturnETag()
    {
        var handler = new CreateRecoveryHandler(HttpStatusCode.OK);
        using var service = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientFactory = new FakeHttpClientFactory(handler)
        });
        var adapter = new GoogleCalendarClientAdapter(service);
        var stableId = Guid.NewGuid().ToString("N");
        var marker = Guid.NewGuid().ToString("N");
        var payload = new Event
        {
            Id = stableId,
            Summary = "Synthetic POST",
            Start = new EventDateTime { DateTimeDateTimeOffset = DateTimeOffset.Parse("2026-11-03T09:00:00Z") },
            End = new EventDateTime { DateTimeDateTimeOffset = DateTimeOffset.Parse("2026-11-03T10:00:00Z") },
            ExtendedProperties = new Event.ExtendedPropertiesData
            {
                Private__ = new Dictionary<string, string> { ["favgcalschedulerclone_operation_marker"] = marker }
            }
        };

        var inserted = await adapter.InsertEventAsync("calendar@example.test", payload);
        var recovered = await adapter.GetEventAsync("calendar@example.test", stableId);

        Assert.Equal([HttpMethod.Post, HttpMethod.Get], handler.Requests.Select(item => item.Method));
        Assert.Contains("/calendars/calendar%40example.test/events", handler.Requests[0].Uri.AbsoluteUri);
        Assert.Contains("/events/" + stableId, handler.Requests[1].Uri.AbsoluteUri);
        using var posted = System.Text.Json.JsonDocument.Parse(handler.Requests[0].Body);
        Assert.Equal(stableId, posted.RootElement.GetProperty("id").GetString());
        Assert.Equal(marker, posted.RootElement.GetProperty("extendedProperties").GetProperty("private")
            .GetProperty("favgcalschedulerclone_operation_marker").GetString());
        Assert.Equal("synthetic-etag", inserted.ETag);
        Assert.Equal("synthetic-etag", recovered.ETag);
        Assert.Equal(marker, recovered.ExtendedProperties!.Private__["favgcalschedulerclone_operation_marker"]);
    }

    [Fact]
    public async Task InsertEventAsync_Preserves409ForStableIdRecoveryDecision()
    {
        var handler = new CreateRecoveryHandler(HttpStatusCode.Conflict);
        using var service = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientFactory = new FakeHttpClientFactory(handler)
        });
        var adapter = new GoogleCalendarClientAdapter(service);

        var exception = await Assert.ThrowsAsync<GoogleApiException>(() => adapter.InsertEventAsync(
            "calendar@example.test", new Event { Id = Guid.NewGuid().ToString("N"), Summary = "Synthetic conflict" }));

        Assert.Equal(HttpStatusCode.Conflict, exception.HttpStatusCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DeleteEventConditionallyAsync_UsesDeleteAndIfMatchHeader()
    {
        var handler = new RecordingHandler();
        using var service = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientFactory = new FakeHttpClientFactory(handler)
        });
        var adapter = new GoogleCalendarClientAdapter(service);

        await adapter.DeleteEventConditionallyAsync("calendar@example.test", "event-1", "\"etag-delete\"");

        Assert.Equal(HttpMethod.Delete, handler.Method);
        Assert.Contains("/calendar/v3/calendars/calendar%40example.test/events/event-1", handler.Uri!.AbsoluteUri);
        Assert.Equal("\"etag-delete\"", handler.IfMatch);
    }

    [Fact]
    public async Task GetPrimaryCalendarAsync_ResolvesAliasToVerifiedConcreteId()
    {
        var handler = new PrimaryCalendarHandler();
        using var service = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientFactory = new FakeHttpClientFactory(handler)
        });
        var adapter = new GoogleCalendarClientAdapter(service);

        var primary = await adapter.GetPrimaryCalendarAsync();

        Assert.Equal("owner@example.test", primary.Id);
        Assert.True(primary.IsPrimary);
        Assert.Contains("/calendarList/primary", handler.Uri!.AbsolutePath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ListInstancesAsync_FollowsAllPagesAndKeepsRequestFilters()
    {
        var handler = new InstancesPagingHandler();
        using var service = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientFactory = new FakeHttpClientFactory(handler)
        });
        var adapter = new GoogleCalendarClientAdapter(service);
        var start = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddDays(90);

        var instances = await adapter.ListInstancesAsync("calendar@example.test", "series-1", start, end,
            showDeleted: true, maxResults: 20);

        Assert.Equal(["instance-1", "instance-2"], instances.Select(item => item.Id));
        Assert.Equal(2, handler.Requests.Count);
        foreach (var request in handler.Requests)
        {
            var query = Uri.UnescapeDataString(request.Query);
            Assert.Contains("maxResults=20", query);
            Assert.Contains("showDeleted=true", query);
            Assert.Contains("timeMin=2026-10-01T00:00:00Z", query);
            Assert.Contains("timeMax=2026-12-30T00:00:00Z", query);
        }
        Assert.Contains("pageToken=page-2", handler.Requests[1].Query);
    }

    [Fact]
    public async Task ListInstancesAsync_RejectsRepeatedPageToken()
    {
        var handler = new RepeatingPageTokenHandler();
        using var service = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientFactory = new FakeHttpClientFactory(handler)
        });
        var adapter = new GoogleCalendarClientAdapter(service);

        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.ListInstancesAsync(
            "calendar@example.test", "series-1", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1),
            showDeleted: true, maxResults: 20));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task SyncDirtyEventsAsync_ResolvesRecurrenceExceptionFromSecondInstancesPage()
    {
        var handler = new SyncInstancesHandler();
        using var service = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientFactory = new FakeHttpClientFactory(handler)
        });
        var repository = new CalendarRepository(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var start = new DateTimeOffset(2026, 10, 5, 9, 0, 0, TimeSpan.Zero);
        var exception = new CalendarEvent
        {
            Id = "local-exception",
            CalendarId = "calendar-id",
            RecurringEventId = "series-id",
            IsRecurrenceException = true,
            OriginalStart = start,
            Start = start,
            End = start.AddHours(1),
            Title = "synthetic exception",
            IsDirty = true
        };
        await repository.SaveEventAsync(exception);
        var oauthPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(oauthPath, "{}");
        try
        {
            var settings = new AppSettings
            {
                OAuthClientJsonPath = oauthPath,
                ActiveCalendarId = "calendar-id",
                VisibleCalendarIds = ["calendar-id"],
                GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(Guid.NewGuid().ToString("N"), "owner@example.test", DateTimeOffset.UtcNow)
            };
            var engine = new GoogleCalendarSyncEngine(repository, new HttpGoogleCalendarApi(service));

            var result = await engine.SyncDirtyEventsAsync(settings, new HashSet<string>(StringComparer.Ordinal) { exception.Id });

            Assert.Equal(1, result.Pushed);
            var stored = await repository.FindEventByIdAsync(exception.Id);
            Assert.Equal("instance-later", stored!.GoogleEventId);
            Assert.Contains(handler.Requests, uri => uri.Query.Contains("pageToken=page-2", StringComparison.Ordinal));
            Assert.Contains(handler.Requests, uri => uri.AbsolutePath.EndsWith("/events/instance-later", StringComparison.Ordinal));
            Assert.Contains(handler.RequestMethods, item => item.Method == HttpMethod.Put && item.Uri.AbsolutePath.EndsWith("/events/instance-later", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(oauthPath);
        }
    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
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
            return request.Method == HttpMethod.Delete
                ? new HttpResponseMessage(HttpStatusCode.NoContent)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"id\":\"event-1\",\"etag\":\"etag-2\",\"summary\":\"updated\"}", Encoding.UTF8, "application/json")
                };
        }
    }

    private sealed class CreateRecoveryHandler(HttpStatusCode postStatus) : HttpMessageHandler
    {
        private string? _postedJson;
        public List<(HttpMethod Method, Uri Uri, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var bytes = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            if (request.Content?.Headers.ContentEncoding.Contains("gzip", StringComparer.OrdinalIgnoreCase) == true)
            {
                await using var input = new MemoryStream(bytes);
                await using var gzip = new GZipStream(input, CompressionMode.Decompress);
                await using var output = new MemoryStream();
                await gzip.CopyToAsync(output, cancellationToken);
                bytes = output.ToArray();
            }
            var body = Encoding.UTF8.GetString(bytes);
            Requests.Add((request.Method, request.RequestUri!, body));
            if (request.Method == HttpMethod.Post)
            {
                if (postStatus == HttpStatusCode.Conflict)
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict)
                    {
                        Content = new StringContent("{\"error\":{\"code\":409,\"message\":\"duplicate stable ID\"}}", Encoding.UTF8, "application/json")
                    };
                }
                _postedJson = body;
            }

            var json = request.Method == HttpMethod.Get
                ? (_postedJson ?? "{}").Replace("\"summary\":\"Synthetic POST\"", "\"summary\":\"Synthetic POST\",\"etag\":\"synthetic-etag\"", StringComparison.Ordinal)
                : body.Replace("\"summary\":\"Synthetic POST\"", "\"summary\":\"Synthetic POST\",\"etag\":\"synthetic-etag\"", StringComparison.Ordinal);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class PrimaryCalendarHandler : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"id\":\"owner@example.test\",\"primary\":true,\"summary\":\"Synthetic primary\"}", Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class InstancesPagingHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri);
            var secondPage = uri.Query.Contains("pageToken=page-2", StringComparison.Ordinal);
            var json = secondPage
                ? "{\"items\":[{\"id\":\"instance-2\"}]}"
                : "{\"nextPageToken\":\"page-2\",\"items\":[{\"id\":\"instance-1\"}]}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class RepeatingPageTokenHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"nextPageToken\":\"repeat\",\"items\":[]}", Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class HttpGoogleCalendarApi(CalendarService service) : IGoogleCalendarApi
    {
        public Task<IGoogleCalendarClient> CreateClientAsync(string clientJsonPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<IGoogleCalendarClient>(new GoogleCalendarClientAdapter(service));
        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, EventDisplayColors>>(DefaultEventColorPalette.All);
        public Task ClearTokensAsync() => Task.CompletedTask;
    }

    private sealed class SyncInstancesHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public List<(HttpMethod Method, Uri Uri)> RequestMethods { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri);
            if (uri.AbsolutePath.EndsWith("/calendarList/primary", StringComparison.Ordinal))
            {
                return Json("{\"id\":\"owner@example.test\",\"primary\":true,\"summary\":\"Synthetic primary\"}");
            }

            RequestMethods.Add((request.Method, uri));
            if (uri.AbsolutePath.EndsWith("/calendarList", StringComparison.Ordinal))
            {
                return Json("{\"items\":[{\"id\":\"calendar-id\",\"summary\":\"Synthetic\"}]}");
            }

            if (uri.AbsolutePath.EndsWith("/instances", StringComparison.Ordinal))
            {
                var secondPage = uri.Query.Contains("pageToken=page-2", StringComparison.Ordinal);
                return Json(secondPage
                    ? "{\"items\":[{\"id\":\"instance-later\",\"etag\":\"instance-etag\",\"summary\":\"synthetic exception\",\"recurringEventId\":\"series-id\",\"originalStartTime\":{\"dateTime\":\"2026-10-05T09:00:00Z\"},\"start\":{\"dateTime\":\"2026-10-05T09:00:00Z\"},\"end\":{\"dateTime\":\"2026-10-05T10:00:00Z\"},\"status\":\"confirmed\"}]}"
                    : "{\"nextPageToken\":\"page-2\",\"items\":[{\"id\":\"instance-first\",\"etag\":\"first-etag\",\"summary\":\"other instance\",\"recurringEventId\":\"series-id\",\"originalStartTime\":{\"dateTime\":\"2026-10-04T09:00:00Z\"},\"start\":{\"dateTime\":\"2026-10-04T09:00:00Z\"},\"end\":{\"dateTime\":\"2026-10-04T10:00:00Z\"},\"status\":\"confirmed\"}]}");
            }

            if (uri.AbsolutePath.EndsWith("/events/instance-later", StringComparison.Ordinal))
            {
                return Json("{\"id\":\"instance-later\",\"etag\":\"instance-etag\",\"summary\":\"synthetic exception\",\"recurringEventId\":\"series-id\",\"originalStartTime\":{\"dateTime\":\"2026-10-05T09:00:00Z\"},\"start\":{\"dateTime\":\"2026-10-05T09:00:00Z\"},\"end\":{\"dateTime\":\"2026-10-05T10:00:00Z\"},\"status\":\"confirmed\"}");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("{\"error\":{\"code\":404,\"message\":\"unexpected synthetic request\"}}", Encoding.UTF8, "application/json")
            });
        }

        private static Task<HttpResponseMessage> Json(string body) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });
    }
}
