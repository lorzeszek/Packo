using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Packo.Models;
using Packo.Models.DTO;
using Packo.Repositories.Interfaces;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.ViewModels;

internal static class GatewayChecks
{
    public static async Task RunAsync(ITripPlacesRepository repository, TripDTO trip, Action<bool, string> check)
    {
        var transport = new Transport();
        var service = new PlaceSuggestionService(transport);
        var places = await service.FindAsync(trip, "pl", ["Q1", "google:OldPlace"], CancellationToken.None);
        check(places.Single().Id == "google:ChIJMuseum" && service.RequiresSignIn,
            "Google discovery uses the authenticated Supabase gateway and parses real place identifiers");
        check(places.Single().Thumbnail?.Reference == "places/ChIJMuseum/photos/thumbnail"
            && places.Single().ForStorage().Thumbnail is null,
            "Search parses transient thumbnail metadata without persisting it");
        var signedOutSession = new SignedOutSession(trip.LocalUserId);
        using var signedOutCache = new TripPlacesSessionCache(signedOutSession);
        var signedOut = new TripPlacesViewModel(repository, service, signedOutSession, signedOutCache);
        await signedOut.LoadAsync(trip);
        signedOut.SetOnline(true);
        check(signedOut.NeedsSignIn && !signedOut.FindCommand.CanExecute(null) && signedOut.CanEdit,
            "Guests can edit their offline list but cannot trigger paid Google discovery");
        check(transport.LastBody.GetProperty("excludedIds").GetArrayLength() == 1
            && !transport.LastBody.TryGetProperty("adultsCount", out _),
            "Only the destination, language and Google exclusion IDs are sent to the gateway");
        transport.NextResponse = new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
        {
            places = Enumerable.Range(0,20).Select(i => new TripPlace { Id = "google:Batch" + i, Name = "Place " + i })
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web))) };
        check((await service.FindAsync(trip, "pl", [], CancellationToken.None)).Count == 20,
            "The real gateway client keeps a full twenty-place batch instead of truncating it to eight");
        var googlePlace = places.Single() with { UserLabel = "Sunday walk", UserNote = "Meet at noon" };
        await repository.ReplaceSuggestionsAsync(trip, PlaceSuggestionService.ContextKey(trip, "pl"), [googlePlace]);
        await repository.SaveAsync(trip, googlePlace);
        var cached = await repository.LoadAsync(trip);
        var saved = cached.Saved.Single().Place;
        check(saved.Id == googlePlace.Id && saved.Name == "" && saved.LocationText == "" && saved.Latitude is null
            && saved.WebsiteUrl is null && saved.Attributions.Count == 0 && cached.Suggestions.Single().Name == "",
            "SQLite stores no Google business name, address, coordinates, website or attribution snapshot");
        check(saved.UserLabel == "Sunday walk" && saved.UserNote == "Meet at noon",
            "A user's own labels and notes remain readable offline beside the saved place ID");
        await repository.SetVisitedAsync(trip, googlePlace.Id, true);
        await repository.SaveAsync(trip, saved with { UserNote = "Meet at one" });
        cached = await repository.LoadAsync(trip);
        check(cached.Saved.Single().Visited && cached.Saved.Single().Place.UserNote == "Meet at one",
            "Editing a Google-place note preserves visited status without persisting fetched Google data");
        check(saved.MapUri.Query.Contains("query_place_id=ChIJMuseum"),
            "A saved Google place can open Maps by its exempt identifier without cached coordinates");
        var beforeSummary = transport.Requests;
        var summary = await service.GetSummaryAsync(saved.Id, "pl", CancellationToken.None);
        check(summary?.Name == "Museum" && transport.Requests == beforeSummary + 1
            && transport.LastBody.GetProperty("action").GetString() == "summary"
            && transport.LastBody.GetProperty("placeId").GetString() == saved.Id,
            "Saved names are restored by their stored IDs using one summary request, without discovery or photo calls");
        transport.NextResponse = new(HttpStatusCode.TooManyRequests) { Content = new StringContent("{\"code\":\"request_too_soon\"}") };
        transport.NextResponse.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
        beforeSummary = transport.Requests;
        check(await service.GetSummaryAsync(saved.Id, "pl", CancellationToken.None) is not null && transport.Requests == beforeSummary + 2,
            "A saved-name cooldown is retried once after a non-debited rejection");
        transport.NextResponse = new(HttpStatusCode.TooManyRequests) { Content = new StringContent("{\"code\":\"premium_limit\"}") };
        beforeSummary = transport.Requests;
        try { await service.GetSummaryAsync(saved.Id, "pl", CancellationToken.None); throw new Exception("Expected metadata quota rejection"); }
        catch (PlacesApiException ex) { check(ex.Code == "premium_limit" && transport.Requests == beforeSummary + 1,
            "Saved-name quota exhaustion is not retried"); }
        transport.NextResponse = new(HttpStatusCode.OK) { Content = new StringContent("{\"place\":{\"id\":\"google:Other\",\"name\":\"Wrong place\"}}") };
        try { await service.GetSummaryAsync(saved.Id, "pl", CancellationToken.None); throw new Exception("Expected mismatched name rejection"); }
        catch (JsonException) { check(true, "A saved-name response for a different ID cannot rename the requested place"); }
        var details = await service.GetDetailsAsync(saved.Id, "pl", CancellationToken.None);
        check(details.PhotoReference == "places/ChIJMuseum/photos/reference" && details.PhotoAttributions!.Single().Name == "Photographer",
            "Photo references and author attributions are loaded only with place details");
        check(details.AvailablePhotos.Count == 1, "Previously deployed single-photo responses remain compatible");
        var multiple = new TripPlaceDetails(details.Place, Photos: [
            new("places/ChIJMuseum/photos/first", [new("First author")]),
            new("places/ChIJMuseum/photos/second", [new("Second author")]),
            new("places/ChIJMuseum/photos/third")]);
        transport.NextResponse = new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(multiple,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))) };
        var photoPair = (await service.GetDetailsAsync(saved.Id, "pl", CancellationToken.None)).AvailablePhotos;
        check(photoPair.Count == 2 && photoPair[0].Attributions!.Single().Name == "First author"
            && photoPair[1].Attributions!.Single().Name == "Second author", "Photo previews select up to two images with separate author credits");
        check(await service.GetWebsiteAsync(saved.Id, CancellationToken.None) == new Uri("https://museum.example"),
            "The official website is requested separately, only when the website action is used");
        check((await service.GetPhotoAsync(details.PhotoReference!, CancellationToken.None))!.SequenceEqual(new byte[] { 1, 2, 3 }),
            "Photos are fetched as in-memory bytes, without a key-bearing or disk-cached image URL");
        transport.NextResponse = new(HttpStatusCode.TooManyRequests) { Content = new StringContent("{\"code\":\"request_too_soon\"}") };
        transport.NextResponse.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
        var beforeRetry = transport.Requests;
        check((await service.GetPhotoAsync(details.PhotoReference!, CancellationToken.None)) is not null && transport.Requests == beforeRetry + 2,
            "A photo cooldown is retried once without retrying a successful or paid failed photo request");
        transport.NextResponse = new(HttpStatusCode.TooManyRequests) { Content = new StringContent("{\"code\":\"demo_exhausted\"}") };
        var beforeLimit = transport.Requests;
        try { await service.GetPhotoAsync(details.PhotoReference!, CancellationToken.None); throw new Exception("Expected photo limit"); }
        catch (PlacesApiException ex) { check(ex.Code == "demo_exhausted" && transport.Requests == beforeLimit + 1,
            "Photo quota exhaustion is not retried"); }
        transport.NextResponse = new(HttpStatusCode.TooManyRequests) { Content = new StringContent("{\"code\":\"request_too_soon\"}") };
        transport.NextResponse.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
        using (var stopPhoto = new CancellationTokenSource())
        {
            var beforeCancel = transport.Requests;
            var loading = service.GetPhotoAsync(details.PhotoReference!, stopPhoto.Token);
            stopPhoto.Cancel();
            try { await loading; throw new Exception("Expected cancellation"); }
            catch (OperationCanceledException) { check(transport.Requests == beforeCancel + 1,
                "Closing the photo preview cancels a pending cooldown before another request is sent"); }
        }
        transport.NextResponse = new(HttpStatusCode.TooManyRequests)
            { Content = new StringContent("{\"code\":\"quota_exceeded\"}") };
        try { await service.FindAsync(trip, "pl", [], CancellationToken.None); throw new Exception("Expected quota rejection"); }
        catch (PlacesApiException ex) { check(ex.ResourceKey == "PlacesQuotaExceeded", "Quota failures have a dedicated localized user message"); }
        foreach (var (code, resource) in new[] {
            ("request_too_soon", "PlacesRequestTooSoon"), ("search_daily_limit", "PlacesSearchDailyLimit"),
            ("details_daily_limit", "PlacesDetailsDailyLimit"), ("photo_daily_limit", "PlacesPhotoDailyLimit"),
            ("website_daily_limit", "PlacesWebsiteDailyLimit"), ("google_rate_limited", "PlacesGoogleRateLimited") })
        {
            transport.NextResponse = new(HttpStatusCode.TooManyRequests)
                { Content = new StringContent(JsonSerializer.Serialize(new { code })) };
            try { await service.FindAsync(trip, "pl", [], CancellationToken.None); throw new Exception("Expected limit rejection"); }
            catch (PlacesApiException ex) { check(ex.ResourceKey == resource, $"{code} has its own localized explanation"); }
        }
        transport.NextResponse = new(HttpStatusCode.OK) { Content = new StringContent("{\"websiteUrl\":\"javascript:alert(1)\"}") };
        check(await service.GetWebsiteAsync(saved.Id, CancellationToken.None) is null, "Invalid website schemes are never launched");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { await service.GetDetailsAsync(saved.Id, "pl", cancelled.Token); throw new Exception("Expected cancellation"); }
        catch (OperationCanceledException) { check(true, "Cancellation reaches the gateway transport"); }
    }

    private sealed class SignedOutSession(string id) : ISessionService
    {
        public string? LocalUserId => id;
        public bool GlobalIsBusy => false;
        public bool IsAuthenticated => false;
    }

    private sealed class Transport : IPlacesTransport
    {
        public JsonElement LastBody;
        public HttpResponseMessage? NextResponse;
        public int Requests;
        public Task<HttpResponseMessage> SendAsync(object body, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests++;
            LastBody = JsonSerializer.SerializeToElement(body);
            if (NextResponse is { } next) { NextResponse = null; return Task.FromResult(next); }
            var place = new TripPlace { Id = "google:ChIJMuseum", Provider = "google", Name = "Museum",
                LocationText = "Restricted Google address", Latitude = 52, Longitude = 21, WebsiteUrl = "https://museum.example",
                Attributions = [new("Provider", "https://provider.example")],
                Thumbnail = new("places/ChIJMuseum/photos/thumbnail", [new("Thumbnail author")]) };
            var action = LastBody.GetProperty("action").GetString();
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (action == "photo")
            {
                response.Content = new ByteArrayContent([1, 2, 3]);
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            }
            else
            {
                object payload = action switch
                {
                    "search" => new { places = new[] { place, place } },
                    "details" => new TripPlaceDetails(place, "places/ChIJMuseum/photos/reference", [new("Photographer", "https://photographer.example")]),
                    "summary" => new { place = place with { LocationText = "", Latitude = null, Longitude = null, WebsiteUrl = null } },
                    "website" => new { websiteUrl = "https://museum.example" },
                    _ => throw new Exception("Unknown action")
                };
                response.Content = new StringContent(JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json");
            }
            return Task.FromResult(response);
        }
    }
}
