using FavGCalSchedulerClone.App.Models;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Calendar.v3;
using Google.Apis.Calendar.v3.Data;
using Google.Apis.Services;

namespace FavGCalSchedulerClone.App.Services;

public sealed class GoogleCalendarApi : IGoogleCalendarApi
{
    public Task ClearTokensAsync()
    {
        var store = new ProtectedFileDataStore(AppPaths.TokenDirectory);
        return store.ClearAsync();
    }

    public async Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default)
    {
        using var service = new CalendarService(new BaseClientService.Initializer
        {
            ApplicationName = "FavGCalSchedulerClone"
        });
        var colors = await service.Colors.Get().ExecuteAsync(cancellationToken);
        return (colors.Event__ ?? new Dictionary<string, ColorDefinition>())
            .Where(item => !string.IsNullOrWhiteSpace(item.Value.Background)
                           && !string.IsNullOrWhiteSpace(item.Value.Foreground))
            .ToDictionary(
                item => item.Key,
                item => new EventDisplayColors(item.Value.Background!, item.Value.Foreground!),
                StringComparer.Ordinal);
    }

    public async Task<IGoogleCalendarClient> CreateClientAsync(
        string clientJsonPath,
        CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(clientJsonPath);
        var secrets = GoogleClientSecrets.FromStream(stream);
        var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
            secrets.Secrets,
            AppPaths.IsAcceptanceMode
                ? GoogleCalendarDefaults.AcceptanceCalendarScopes
                : GoogleCalendarDefaults.CalendarScopes,
            "personal-user",
            cancellationToken,
            new ProtectedFileDataStore(AppPaths.TokenDirectory));

        var service = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = "FavGCalSchedulerClone"
        });
        return new GoogleCalendarClient(service, secrets.Secrets.ClientId);
    }

    internal sealed class GoogleCalendarClient(CalendarService service, string? oauthClientId = null)
        : GoogleCalendarClientAdapter(service, oauthClientId);
}
