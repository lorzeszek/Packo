using System.Net;
using System.Text.Json;
using Packo.Models;
using Packo.Services;
using Packo.Services.Interfaces;
using Packo.ViewModels;

internal static class PremiumChecks
{
    public static async Task RunAsync(Action<bool,string> check)
    {
        var demo = new AccountAccess("demo", null, null, null,
            [new("search",5,1,4,4),new("details",10,2,8,8),new("photo",10,3,7,6),new("website",5,0,5,5)], DateTimeOffset.UtcNow);
        var transport = new AccessTransport(demo);
        var parsed = await new AccountAccessService(transport).GetAsync(CancellationToken.None);
        check(parsed.Plan == "demo" && parsed.Quotas.Count == 4
            && transport.Body.GetProperty("action").GetString() == "access" && transport.Body.EnumerateObject().Count() == 1,
            "Access checks send no caller-supplied account ID or Premium claim");
        var service = new AccessService(demo);
        var session = new Session();
        var view = new PremiumViewModel(service, session);
        check(view.SettingsButtonLabel == "PremiumAccessStatus", "Unchecked access uses a neutral Settings action rather than a purchase prompt");
        check(view.AnnualSelected && !view.MonthlySelected && PremiumViewModel.MonthlyPrice == 14.99m
            && PremiumViewModel.AnnualPrice == 99.99m && Math.Round((1 - PremiumViewModel.AnnualPrice / (12 * PremiumViewModel.MonthlyPrice)) * 100) == 44,
            "The offer defaults to annual billing with an accurate 44 percent comparison to twelve monthly payments");
        view.SelectMonthlyCommand.Execute(null);
        check(view.MonthlySelected && !view.AnnualSelected && service.Requests == 0,
            "Selecting a preview plan neither purchases nor changes account access");
        view.Activate(); view.SetOnline(true);
        service.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var initialCheck = view.RefreshAsync();
        check(view.IsWorking && !view.ShowOffer, "The purchase offer is hidden until an authenticated account's first status check completes");
        service.Pending.SetResult(demo);
        await initialCheck;
        service.Pending = null;
        check(view.HasAccess && !view.IsPremium && view.Quotas.Count == 3
            && view.Quotas[1].Remaining == "7 of 10" && view.Quotas[1].TodayRemaining == "Today: 6",
            "The Demo screen shows the photo-transfer allowance for thumbnail previews");
        service.Value = demo with { Quotas = demo.Quotas.Select(x => x.Action == "details" ? x with { Remaining = 0 } : x).ToArray() };
        await view.RefreshAsync();
        check(view.Quotas[1].Remaining == "7 of 10", "Thumbnail allowance is independent of the saved-name details allowance");
        check(view.SettingsButtonLabel == "BuyPremium" && view.SettingsDescription == "PremiumOfferSettingsIntro",
            "Verified Demo accounts see the Premium offer in Settings");
        service.Value = demo with { Plan = "premium", Source = "manual", PremiumUntil = DateTimeOffset.UtcNow.AddDays(30),
            PeriodEnd = DateTimeOffset.UtcNow.AddDays(10) };
        await view.RefreshAsync();
        check(view.IsPremium && !view.ShowOffer && view.SourceDescription == "PremiumManualAccess", "An active Premium account is not shown a purchase offer");
        check(view.SettingsButtonLabel == "PremiumYourPlan" && view.SettingsDescription == view.AccessDescription,
            "A manual Premium grant replaces the Settings purchase prompt with the active plan and expiry");
        service.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var offerFrames = new List<bool>();
        System.ComponentModel.PropertyChangedEventHandler watchOffer = (_, e) =>
        { if (e.PropertyName == nameof(view.ShowOffer)) offerFrames.Add(view.ShowOffer); };
        view.PropertyChanged += watchOffer;
        var refreshPremium = view.RefreshAsync();
        check(view.IsWorking && view.IsPremium && view.HasAccess && !view.ShowOffer
            && view.SettingsButtonLabel == "PremiumYourPlan", "Refreshing Premium retains its active status and Settings action while awaiting the server");
        service.Pending.SetResult(service.Value);
        await refreshPremium;
        view.PropertyChanged -= watchOffer;
        service.Pending = null;
        check(offerFrames.Count > 0 && offerFrames.All(visible => !visible), "No notification during a Premium refresh reveals the payment offer");
        var premium = service.Value;
        service.Value = demo;
        await view.RefreshAsync();
        check(view.SettingsButtonLabel == "BuyPremium" && !view.IsPremium,
            "Refreshing after Premium revocation restores the Demo purchase action");
        service.Value = premium;
        await view.RefreshAsync();
        service.Fail = true;
        await view.RefreshAsync();
        check(view.HasAccess && view.IsPremium && !view.ShowOffer && view.HasMessage,
            "A failed refresh keeps the same account's last verified display with a message rather than showing a purchase offer");
        service.Fail = false;
        var beforeOffline = service.Requests;
        view.SetOnline(false); await view.RefreshAsync();
        check(view.CanRequestRefresh && !view.CanRefresh && service.Requests == beforeOffline && view.IsPremium && !view.ShowOffer && view.HasMessage,
            "Checking access offline preserves the last verified display without a server request or a purchase flash");
        view.SetOnline(true);
        service.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = view.RefreshAsync();
        session.ChangeAccount("bob");
        service.Pending.SetResult(service.Value);
        await pending;
        check(!view.IsPremium && !view.HasAccess && view.Quotas.Count == 0,
            "A late response after switching accounts cannot reveal or activate the previous account's Premium");
        check(view.SettingsButtonLabel == "PremiumAccessStatus", "Settings does not keep the previous account's active-plan action");
        view.Deactivate();
        service.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        view.Activate();
        var abandoned = view.RefreshAsync();
        var oldRequest = service.Pending;
        view.Deactivate(); view.Activate();
        service.Pending = null;
        await view.RefreshAsync();
        oldRequest.SetException(new HttpRequestException("Late failure"));
        await abandoned;
        check(view.IsPremium && !view.HasMessage && !view.IsWorking,
            "Returning to Settings can refresh immediately while an older cancelled access check is still completing");
        service.Value = demo;
        await view.RefreshAsync();
        service.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldBalance = service.Pending;
        var oldStatus = view.RefreshAsync();
        service.Pending = null;
        service.Value = demo with { Quotas = [new("search", 5, 2, 3)] };
        await view.RefreshAfterPlacesRequestAsync();
        oldBalance.SetResult(demo);
        await oldStatus;
        check(view.FreeSearchesRemaining == 3,
            "A late status response started before discovery cannot restore the old free search balance");
        service.Fail = true;
        await view.RefreshAfterPlacesRequestAsync();
        check(view.FreeSearchesRemaining is null,
            "A failed balance refresh after discovery hides the unknown total instead of displaying stale credits");
        service.Fail = false;
        view.Deactivate();
        session.ChangeAccount("carol");
        check(!view.IsPremium && !view.HasAccess,
            "Account changes clear Premium even when its page is closed");
        service.Value = premium with { PremiumUntil = DateTimeOffset.UtcNow.AddMilliseconds(120) };
        await view.RefreshAsync();
        check(view.IsPremium, "A short grant is active before its expiry");
        await Task.Delay(180);
        check(!view.IsPremium, "A Premium grant expires even while its page is closed");
        check(new PlacesApiException("demo_exhausted").ResourceKey == "PlacesDemoExhausted"
            && new PlacesApiException("premium_limit").ResourceKey == "PlacesPremiumLimit",
            "Demo and Premium allowance exhaustion retain distinct API resource keys");
    }
    private sealed class AccessTransport(AccountAccess access) : IPlacesTransport
    {
        public JsonElement Body;
        public Task<HttpResponseMessage> SendAsync(object body, CancellationToken token)
        {
            Body = JsonSerializer.SerializeToElement(body);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(access, new JsonSerializerOptions(JsonSerializerDefaults.Web))) });
        }
    }
    private sealed class AccessService(AccountAccess access) : IAccountAccessService
    {
        public AccountAccess Value = access;
        public int Requests;
        public bool Fail;
        public TaskCompletionSource<AccountAccess>? Pending;
        public Task<AccountAccess> GetAsync(CancellationToken token)
        {
            Requests++;
            if (Fail) throw new HttpRequestException();
            return Pending?.Task ?? Task.FromResult(Value);
        }
    }
}
