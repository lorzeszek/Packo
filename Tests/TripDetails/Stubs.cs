// Host-only substitutes for MAUI navigation and unrelated application services.
using CommunityToolkit.Mvvm.ComponentModel;
using Packo.Interfaces;
using Packo.Repositories.Interfaces;
using Packo.Services.Interfaces;
using Packo.Models.DTO;
using Packo.Repositories.Models;

public static class MainThread
{
    public static void BeginInvokeOnMainThread(Action action) => action();
}

public class ShellNavigationQueryParameters : Dictionary<string, object> { }
public interface IQueryAttributable { void ApplyQueryAttributes(IDictionary<string, object> query); }
public sealed class Command(Action execute) : System.Windows.Input.ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute();
}
public sealed class Shell
{
    public static Shell Current { get; } = new();
    public string? Route { get; private set; }
    public int NavigationCount { get; private set; }
    public IDictionary<string, object>? Query { get; private set; }
    public Navigation Navigation { get; } = new();
    public Task GoToAsync(string route, IDictionary<string, object>? query = null)
    {
        Route = route;
        NavigationCount++;
        Query = query;
        return Task.CompletedTask;
    }
    public Task GoToAsync(string route, bool animate, IDictionary<string, object> query) => GoToAsync(route, query);
}
public sealed class Navigation { public Task PopAsync(bool animated) => Task.CompletedTask; }
public enum NetworkAccess { None, Internet }
public sealed class Connectivity
{
    public static Connectivity Current { get; } = new();
    public NetworkAccess NetworkAccess { get; set; }
}
namespace Packo.Popups
{
    public static class ConfirmPopup
    {
        public static Func<Task<bool>> Confirm { get; set; } = () => Task.FromResult(false);
        public static string? ConfirmationMessage { get; private set; }
        public static int ConfirmationCount { get; private set; }
        public static string? LastMessage { get; private set; }

        public static Task<bool> AskAsync(string title, string? message = null,
            string? confirmText = null, string? cancelText = null)
        {
            ConfirmationMessage = message;
            ConfirmationCount++;
            return Confirm();
        }

        public static Task ShowMessageAsync(string title, string message)
        {
            LastMessage = message;
            return Task.CompletedTask;
        }
    }
}

namespace Packo.Services.Interfaces
{
    public interface ISessionService
    {
        string? LocalUserId { get; }
        bool GlobalIsBusy { get; set; }
        string? UserId => "remote";
        Task<bool> TryRecoverSessionAsync(bool forceRefresh = false) => Task.FromResult(false);
        Task SwitchToGuestAsync() => Task.CompletedTask;
        void SetLocalUser(string id) { }
        bool IsAuthenticated => false;
    }
    public interface ILocalUserService
    {
        Task<LocalUser> GetOrCreateLocalUserAsync();
    }
    public record LocalUser(string LocalUserId);
    public interface ISupabaseService
    {
        AuthClient Client { get; }
        Task EnsureRealtimeConnectedAsync() => Task.CompletedTask;
    }
    public sealed partial class AuthClient
    {
        public AuthClient Auth => this;
        public Task SignOut() => Task.CompletedTask;
    }
    public interface IWeatherPreloadService { void Invalidate(); }
}
namespace Packo.Interfaces { public interface IGoogleAuthService { } }
namespace Packo.Repositories.Interfaces
{
    public interface IPackingItemRepository
    {
        Task UnsubscribeFromPackingItemChangesAsync();
        Task AddPackingItemsAsync(List<PackingItemDTO> items) => Task.CompletedTask;
    }
    public interface ITripRepository
    {
        event Action<TripDTO, string>? TripChanged;
        Task DeleteTripAsync(TripDTO trip);
        Task<int> AddTripAsync(TripDTO trip, bool deferRemoteSync = false) => Task.FromResult(1);
        Task<bool> CanCreateActiveTripAsync() => Task.FromResult(true);
        Task<bool> UpdateTripCoverAsync(TripDTO trip, Packo.Models.Enums.CoverThemeType coverTheme) => Task.FromResult(false);
        Task<TripDTO?> GetTripAsync(TripDTO trip) => Task.FromResult<TripDTO?>(trip);
        Task<TripDTO?> GetLocalTripAsync(int localTripId, string localUserId) => Task.FromResult<TripDTO?>(null);
        Task UpdateTripAsync(TripDTO trip, bool deferRemoteSync = false) => Task.CompletedTask;
        Task<IReadOnlyList<TripWithStats>> GetActiveTripsWithStatsAsync()
            => Task.FromResult<IReadOnlyList<TripWithStats>>([]);
        Task DeleteLocalTrips() => Task.CompletedTask;
        Task UnsubscribeFromTripChangesAsync() => Task.CompletedTask;
        Task SyncPendingChangesAsync() => Task.CompletedTask;
        Task StartRealtimeAsync() => Task.CompletedTask;
        Task<bool> IsChannelCreatedAsync() => Task.FromResult(false);
        Task<IReadOnlyList<string>> GetActiveDestinationsAsync() => Task.FromResult<IReadOnlyList<string>>([]);
        Task SaveDocAsync(TripDocumentDTO document) => Task.CompletedTask;
        Task<List<Packo.Models.SQLite.SQLiteTripDocument>> GetByTripDocsAsync() => Task.FromResult(new List<Packo.Models.SQLite.SQLiteTripDocument>());
        Task DeleteDocAsync(Guid id) => Task.CompletedTask;
    }
}
namespace Packo.Views
{
    public class TripSetupPage { }
}
namespace Packo.ViewModels
{
    public abstract class BaseViewModel : ObservableObject
    {
        public ISessionService Session { get; }
        public string Title { get; set; } = string.Empty;
        protected readonly ITripRepository _tripRepository;
        protected readonly IPackingItemRepository _packingItemRepository;
        protected readonly ISupabaseService _supabase;
        protected readonly ILocalUserService _localUserService;
        public Subscription? _subscription;
        protected BaseViewModel(ILocalUserService localUserService, ISupabaseService supabase,
            ISessionService session, IPackingItemRepository packing, ITripRepository trips,
            IGoogleAuthService google)
        {
            Session = session;
            _tripRepository = trips;
            _packingItemRepository = packing;
            _supabase = supabase;
            _localUserService = localUserService;
        }
        protected virtual Task OnNavigatedToAsync(IDictionary<string, object> query) => Task.CompletedTask;
        public virtual Task OnNavigatedFromAsync(IDictionary<string, object> query) => Task.CompletedTask;
    }
    public sealed class Subscription { public void Unsubscribe() { } }
}
namespace Packo.Services
{
    public sealed class LocalizationResourceManager
    {
        public static LocalizationResourceManager Instance { get; } = new();
        public string CurrentLanguage => "en";
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public string this[string key] => key switch
        {
            "DeleteTripConfirm" => "Delete trip {0}?",
            "StartsAt" => "Starts today at {0}",
            "EndsAt" => "Ends today at {0}",
            _ => key
        };
        public void ChangeLanguage() => PropertyChanged?.Invoke(this, new(null));
    }
}
