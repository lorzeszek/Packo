using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Packo.Extensions;
using Packo.Models;
using Packo.Services;
using Packo.Services.Interfaces;

namespace Packo.ViewModels;

public sealed class PremiumViewModel : ObservableObject
{
    private readonly IAccountAccessService _access;
    private readonly ISessionService _session;
    private CancellationTokenSource? _request;
    private CancellationTokenSource? _expiry;
    private AccountAccess? _snapshot;
    private string? _snapshotAccount;
    private bool _searchBalanceKnown;
    private bool _online, _working, _active;
    private string? _messageKey;
    private bool _annualSelected = true;
    public const decimal MonthlyPrice = 14.99m;
    public const decimal AnnualPrice = 99.99m;
    private static LocalizationResourceManager Strings => LocalizationResourceManager.Instance;
    public PremiumViewModel(IAccountAccessService access, ISessionService session)
    {
        (_access, _session) = (access, session);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => CanRefresh);
        SelectMonthlyCommand = new RelayCommand(() => AnnualSelected = false);
        SelectAnnualCommand = new RelayCommand(() => AnnualSelected = true);
        // This view model is shared by the app and both Premium entry points.
        // Account changes must invalidate appearance access even while Settings is closed.
        if (_session is INotifyPropertyChanged changes) changes.PropertyChanged += SessionChanged;
    }
    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand SelectMonthlyCommand { get; }
    public IRelayCommand SelectAnnualCommand { get; }
    public bool AnnualSelected
    {
        get => _annualSelected;
        private set { if (SetProperty(ref _annualSelected, value)) Notify(); }
    }
    public bool MonthlySelected => !AnnualSelected;
    public bool ShowOffer => !IsPremium && (HasAccess || !_session.IsAuthenticated);
    private static string Price(decimal value) => value.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo(
        Strings.CurrentLanguage == "pl" ? "pl-PL" : "en-US")) + (Strings.CurrentLanguage == "pl" ? " zł" : " PLN");
    public string MonthlyPriceText => Price(MonthlyPrice);
    public string AnnualPriceText => Price(AnnualPrice);
    public string AnnualEquivalentText => string.Format(Strings["PremiumAnnualEquivalent"], Price(AnnualPrice / 12));
    public string AnnualComparisonText => string.Format(Strings["PremiumAnnualComparison"], Price(MonthlyPrice * 12));
    public string SavingsText => string.Format(Strings["PremiumAnnualSavings"], Math.Round((1 - AnnualPrice / (MonthlyPrice * 12)) * 100));
    public string SelectedPriceText => string.Format(Strings[AnnualSelected ? "PremiumAnnualTotal" : "PremiumMonthlyTotal"],
        AnnualSelected ? AnnualPriceText : MonthlyPriceText);
    public ObservableRangeCollection<PremiumQuotaViewModel> Quotas { get; } = new();
    public bool IsWorking => _working;
    public bool CanRefresh => _online && _session.IsAuthenticated && !_session.GlobalIsBusy && !_working;
    public bool CanRequestRefresh => !_working && !_session.GlobalIsBusy && (!_online || _session.IsAuthenticated);
    public bool HasAccess => _snapshot is not null && _snapshotAccount == _session.UserId;
    public int? FreeSearchesRemaining => _searchBalanceKnown && HasAccess && _session.IsAuthenticated && _snapshot?.Plan == "demo"
        ? _snapshot.Quotas.FirstOrDefault(quota => quota.Action == "search")?.Remaining : null;
    public bool IsPremium => HasAccess && _session.IsAuthenticated && _snapshot?.Plan == "premium"
        && _snapshot.PremiumUntil > DateTimeOffset.UtcNow;
    public string SettingsButtonLabel => Strings[!HasAccess ? "PremiumAccessStatus"
        : IsPremium ? "PremiumYourPlan" : "BuyPremium"];
    public string SettingsDescription => IsPremium ? AccessDescription
        : HasAccess ? Strings["PremiumOfferSettingsIntro"]
        : HasMessage ? Message : Strings["PremiumCheckAccess"];
    public string PlanLabel => Strings[!HasAccess ? "PremiumAccessStatus" : IsPremium ? "PremiumActive" : "PremiumDemo"];
    public string AccessDescription => !HasAccess ? Strings["PremiumCheckAccess"]
        : IsPremium ? string.Format(Strings["PremiumValidUntil"], _snapshot?.PremiumUntil?.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture))
        : Strings["PremiumDemoDescription"];
    public string RenewalDescription => HasAccess && _snapshot?.PeriodEnd is { } end
        ? string.Format(Strings["PremiumLimitsRenew"], end.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture))
        : Strings["PremiumDemoOnce"];
    public string SourceDescription => HasAccess && _snapshot?.Source == "manual" ? Strings["PremiumManualAccess"] : string.Empty;
    public string DailyDescription => HasAccess && _snapshot?.DailyResetAt is { } day
        ? string.Format(Strings["PremiumPilotDaily"], day.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture)) : string.Empty;
    public string Message => _messageKey is null ? string.Empty : Strings[_messageKey];
    public bool HasMessage => _messageKey is not null;
    public void SetOnline(bool online)
    {
        _online = online;
        if (!online) CancelRequest();
        Notify();
    }
    public void Activate()
    {
        if (_active) return;
        _active = true;
        if (_snapshotAccount != _session.UserId) ClearAccess();
        Strings.PropertyChanged += LanguageChanged;
    }
    public void Deactivate()
    {
        _active = false;
        CancelRequest();
        Strings.PropertyChanged -= LanguageChanged;
    }
    private void SessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (null or "" or nameof(ISessionService.UserId)
            or nameof(ISessionService.LocalUserId) or nameof(ISessionService.IsAuthenticated)
            or nameof(ISessionService.GlobalIsBusy))) return;
        CancelRequest();
        if (_snapshotAccount != _session.UserId || !_session.IsAuthenticated) ClearAccess();
        _messageKey = null;
        Notify();
    }
    private void ClearAccess()
    {
        _expiry?.Cancel();
        _searchBalanceKnown = false;
        _snapshot = null; _snapshotAccount = null; Quotas.Clear();
    }

    private async Task NotifyAtExpiryAsync(DateTimeOffset until)
    {
        _expiry?.Cancel();
        using var expiry = new CancellationTokenSource();
        _expiry = expiry;
        try
        {
            // Long grants may exceed Task.Delay's maximum supported interval.
            while (until > DateTimeOffset.UtcNow)
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp((until - DateTimeOffset.UtcNow).TotalSeconds, 0.001, 86400)), expiry.Token);
            Notify();
        }
        catch (OperationCanceledException) { }
        finally { if (ReferenceEquals(_expiry, expiry)) _expiry = null; }
    }
    private void CancelRequest()
    {
        var request = _request;
        _request = null;
        _working = false;
        request?.Cancel();
    }
    private void LanguageChanged(object? sender, PropertyChangedEventArgs e) { RebuildQuotas(); Notify(); }
    public Task RefreshAfterPlacesRequestAsync()
    {
        // A status response started before the search may contain the old balance.
        CancelRequest();
        _searchBalanceKnown = false;
        return RefreshAsync();
    }
    public async Task RefreshAsync()
    {
        if (_working) return;
        if (_snapshotAccount != _session.UserId) ClearAccess();
        if (!CanRefresh)
        {
            _messageKey = !_session.IsAuthenticated ? "PremiumSignIn" : _session.GlobalIsBusy ? "PremiumPleaseWait" : "PremiumOnline";
            Notify(); return;
        }
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        _request?.Cancel(); _request = request;
        var account = _session.UserId;
        // Keep the last verified display for this account while checking again.
        // Actual access is still verified by the server for each Places action.
        _working = true; _messageKey = null; Notify();
        try
        {
            var result = await _access.GetAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (account != _session.UserId || !_session.IsAuthenticated || !ReferenceEquals(_request, request)) return;
            _snapshot = result;
            _snapshotAccount = account;
            _searchBalanceKnown = true;
            _expiry?.Cancel();
            if (IsPremium && result.PremiumUntil is { } until) _ = NotifyAtExpiryAsync(until);
            RebuildQuotas();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Premium access: {ex.GetType().Name}");
            if (account == _session.UserId && ReferenceEquals(_request, request))
            {
                if (ex is PlacesApiException { Code: "sign_in_required" }) ClearAccess();
                _messageKey = ex is PlacesApiException { Code: "sign_in_required" } ? "PremiumSignIn" : "PremiumUnavailable";
            }
        }
        finally { if (ReferenceEquals(_request, request)) { _request = null; _working = false; Notify(); } }
    }
    private void RebuildQuotas()
    {
        var rows = new List<PremiumQuotaViewModel>();
        void Add(string label, AccessQuota quota) => rows.Add(new(Strings[label],
            string.Format(Strings["PremiumRemaining"], quota.Remaining, quota.Limit),
            string.Format(Strings["PremiumTodayRemaining"], quota.TodayRemaining ?? quota.Remaining)));
        var quotas = HasAccess ? _snapshot?.Quotas ?? [] : [];
        if (quotas.FirstOrDefault(x => x.Action == "search") is { } search) Add("PremiumSearches", search);
        var photo = quotas.FirstOrDefault(x => x.Action == "photo");
        if (photo is not null) Add("PremiumPhotos", photo);
        if (quotas.FirstOrDefault(x => x.Action == "website") is { } website) Add("PremiumWebsites", website);
        Quotas.ReplaceRange(rows);
    }
    private void Notify()
    {
        foreach (var name in new[] { nameof(IsWorking), nameof(CanRefresh), nameof(CanRequestRefresh), nameof(HasAccess), nameof(IsPremium), nameof(FreeSearchesRemaining), nameof(PlanLabel),
            nameof(SettingsButtonLabel), nameof(SettingsDescription),
            nameof(AccessDescription), nameof(RenewalDescription), nameof(SourceDescription), nameof(DailyDescription), nameof(Message), nameof(HasMessage) }) OnPropertyChanged(name);
        foreach (var name in new[] { nameof(MonthlySelected), nameof(AnnualSelected), nameof(ShowOffer), nameof(MonthlyPriceText),
            nameof(AnnualPriceText), nameof(AnnualEquivalentText), nameof(AnnualComparisonText), nameof(SavingsText), nameof(SelectedPriceText) }) OnPropertyChanged(name);
        RefreshCommand.NotifyCanExecuteChanged();
    }
}

public sealed record PremiumQuotaViewModel(string Label, string Remaining, string TodayRemaining);
