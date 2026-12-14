using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Packo.Extensions;
using Packo.Interfaces;
using Packo.Messages;
using Packo.Models.DTO;
using Packo.Popups;
using Packo.Repositories.Interfaces;
using Packo.Repositories.Models;
using Packo.Services.Interfaces;
using Packo.Services;
using Packo.Views;
using System.Windows.Input;
using System.Globalization;
using System.ComponentModel;
using System.Collections.ObjectModel;
using Packo.Models.Enums;

namespace Packo.ViewModels
{
    public sealed class TripGroup(TripStatus status) : ObservableCollection<TripViewModel>
    {
        public TripStatus Status { get; } = status;
        public string Title => LocalizationResourceManager.Instance[Status switch
        {
            TripStatus.Current => "TripsCurrentSection",
            TripStatus.Completed => "TripsPastSection",
            _ => "TripsUpcomingSection"
        }];
        public string Icon => Status switch
        {
            TripStatus.Current => "\ue539",
            TripStatus.Completed => "\ue889",
            _ => "\ue935"
        };

        public void RefreshTitle() => OnPropertyChanged(new PropertyChangedEventArgs(nameof(Title)));
    }

    public partial class TripListViewModel : BaseViewModel
    {
        private readonly ITripListPreloadService _tripListPreloadService;
        private readonly IWeatherPreloadService _weatherPreloadService;

        public ObservableRangeCollection<TripViewModel> Trips { get; } = new();
        public ObservableCollection<TripGroup> TripGroups { get; } = new();

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (SetProperty(ref _isLoading, value))
                    NotifyListVisibility();
            }
        }

        private bool _hasLoadError;
        public bool HasLoadError
        {
            get => _hasLoadError;
            private set
            {
                if (SetProperty(ref _hasLoadError, value))
                    NotifyListVisibility();
            }
        }

        public bool ShowTrips => _isLoaded && !IsLoading && !HasLoadError;
        public bool HasTrips => ShowTrips && Trips.Count > 0;
        public bool ShowEmptyState => ShowTrips && Trips.Count == 0;

        private void NotifyListVisibility()
        {
            OnPropertyChanged(nameof(ShowTrips));
            OnPropertyChanged(nameof(HasTrips));
            OnPropertyChanged(nameof(ShowEmptyState));
        }
        public IAsyncRelayCommand RetryLoadCommand { get; }

        public IAsyncRelayCommand<TripViewModel> OpenTripDetailsCommand { get; }

        //
        public ICommand AddTripCommand => new Command(async () => await AddTrip("wycieczka 1 test"));
        public IAsyncRelayCommand<TripViewModel> TrashTripCommand { get; }
        public IAsyncRelayCommand<TripViewModel> DeleteTripCommand => TrashTripCommand;

        [RelayCommand]
        private async Task EditTripAsync(TripViewModel trip)
        {
            if (trip.TripModel.IsJoinedTrip)
                return;
            if (trip == null || Session.GlobalIsBusy)
                return;
            await Shell.Current.GoToAsync(nameof(TripSetupPage), new ShellNavigationQueryParameters
            {
                ["editTrip"] = trip.TripModel
            });
        }
        public IAsyncRelayCommand LogoutCommand => new AsyncRelayCommand(async () => await Logout());

        //public IAsyncRelayCommand LoginWithGoogleCommand { get; }

        public TripListViewModel(ILocalUserService localUserService, ISupabaseService supabase, ISessionService sessionService, IPackingItemRepository packingItemRepository, ITripRepository tripRepository, IGoogleAuthService googleAuthService, ITripListPreloadService tripListPreloadService, IWeatherPreloadService weatherPreloadService) : base(localUserService, supabase, sessionService, packingItemRepository, tripRepository, googleAuthService)
        {
            _tripListPreloadService = tripListPreloadService;
            _weatherPreloadService = weatherPreloadService;
            Trips.CollectionChanged += (_, _) =>
            {
                RefreshTripGroups();
                NotifyListVisibility();
            };
            RetryLoadCommand = new AsyncRelayCommand(() => LoadData(forceRefresh: true, retry: true));

            Title = LocalizationResourceManager.Instance["TabTrips"];
            LocalizationResourceManager.Instance.PropertyChanged += (_, _) =>
            {
                Title = LocalizationResourceManager.Instance["TabTrips"];
                foreach (var group in TripGroups)
                    group.RefreshTitle();
            };

            //LoginWithGoogleCommand = new AsyncRelayCommand(LoginWithGoogle, () => !IsBusy);

            OpenTripDetailsCommand = new AsyncRelayCommand<TripViewModel>(OpenTripDetailsAsync, trip => !Session.GlobalIsBusy);
            TrashTripCommand = new AsyncRelayCommand<TripViewModel>(DeleteTripAsync, trip => !Session.GlobalIsBusy);


            // Subscribe to login completed message
            WeakReferenceMessenger.Default.Register<LoginCompletedMessage>(this, async (r, m) =>
            {
                await OnLoginCompleted();
            });

            WeakReferenceMessenger.Default.Register<TripDataChangedMessage>(this, (_, _) => _isDirty = true);

            WeakReferenceMessenger.Default.Register<TripListViewModel, TripUpdatedMessage>(this, (recipient, message) =>
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (message.Trip.LocalUserId != recipient.Session.LocalUserId)
                        return;
                    if (recipient.Trips.FirstOrDefault(x => message.MatchesTrip(x.TripModel)) is { } trip)
                    {
                        trip.UpdateFromTrip(message.Trip);
                        recipient.RefreshTripSchedules(forceSort: true);
                    }
                });
            });

            WeakReferenceMessenger.Default.Register<PackingProgressChangedMessage>(this, (_, message) =>
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (message.LocalUserId == Session.LocalUserId
                        && Trips.FirstOrDefault(x => message.MatchesTrip(x.TripModel)) is { } trip)
                        trip.PackingSummary = message.PackingSummary;
                });
            });

            WeakReferenceMessenger.Default.Register<LogoutCompletedMessage>(this, async (r, m) =>
            {
                await OnLogoutCompleted();
                //MainThread.BeginInvokeOnMainThread(() => Trips.Clear());
            });
        }

        private async Task OnLoginCompleted()
        {
            _tripRepository.TripChanged -= OnTripChanged;
            _tripRepository.TripChanged += OnTripChanged;
            _tripListPreloadService.Invalidate();
            await LoadData(forceRefresh: true);
        }

        private async Task OnLogoutCompleted()
        {
            Trips.Clear();
            _isLoaded = false;
            NotifyListVisibility();
            _tripListPreloadService.Invalidate();
            _weatherPreloadService.Invalidate();
            await LoadData(forceRefresh: true);
        }

        private async Task OpenTripDetailsAsync(TripViewModel? trip)
        {
            if (trip == null || Session.GlobalIsBusy)
                return;

            await Shell.Current.GoToAsync(StartViewModel.Route, new ShellNavigationQueryParameters
            {
                ["trip"] = trip.TripModel
            });
        }

        private async Task DeleteTripAsync(TripViewModel? trip)
        {
            if (trip == null || trip.TripModel.IsJoinedTrip || Session.GlobalIsBusy)
                return;

            var strings = LocalizationResourceManager.Instance;
            var confirmed = await ConfirmPopup.AskAsync(
                strings["DeleteTrip"],
                string.Format(CultureInfo.CurrentUICulture, strings["DeleteTripConfirm"], trip.Destination),
                strings["Delete"], strings["Cancel"]);

            if (!confirmed)
                return;

            try
            {
                await _tripRepository.DeleteTripAsync(trip.TripModel);
                Trips.Remove(trip);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Trip deletion failed: {ex}");
                await ConfirmPopup.ShowMessageAsync(strings["Error"], strings["DeleteTripError"]);
            }
        }

        private bool _openingTripSetup;

        private async Task AddTrip(string destinationName)
        {
            if (_openingTripSetup || Session.GlobalIsBusy) return;
            _openingTripSetup = true;
            try
            {
                if (!await _tripRepository.CanCreateActiveTripAsync())
                {
                    var strings = LocalizationResourceManager.Instance;
                    if (await ConfirmPopup.AskAsync(strings["TripLimitReachedTitle"], strings["TripLimitReachedMessage"],
                        strings["BuyPremium"], strings["Cancel"]))
                        await Shell.Current.GoToAsync("Premium");
                    return;
                }
                await Shell.Current.GoToAsync(nameof(TripSetupPage));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Trip creation could not be opened: {ex}");
                var strings = LocalizationResourceManager.Instance;
                await ConfirmPopup.ShowMessageAsync(strings["Error"], strings["SaveTripError"]);
            }
            finally { _openingTripSetup = false; }

            //if (Session.LocalUserId == null)
            //{
            //    var localUser = await _localUserService.CreateLocalUserAsync();

            //    Session.SetLocalUser(localUser.LocalUserId);
            //}

            //await _tripRepository.AddTripAsync(new TripDTO { IsActive = true, Destination = destinationName, CreatedDate = DateTime.Now, RemoteUserId = Session.UserId, LocalUserId = Session.LocalUserId });

            //if (!Session.IsAuthenticated)
            //{
            //    await LoadData();
            //}
        }

        public async Task Logout()
        {
            var confirmed = await ConfirmPopup.AskAsync(
                LocalizationResourceManager.Instance["LogoutConfirmTitle"],
                LocalizationResourceManager.Instance["LogoutConfirmMessage"]);

            if (confirmed)
            {
                //_tripRepository.TripChanged -= OnTripChanged;
                await _tripRepository.UnsubscribeFromTripChangesAsync();
                await _packingItemRepository.UnsubscribeFromPackingItemChangesAsync();
                await Session.SwitchToGuestAsync();
                WeakReferenceMessenger.Default.Send(new LogoutCompletedMessage());
                await Shell.Current.GoToAsync("//TripList");
            }
        }

        //private async Task LoginWithGoogle()
        //{
        //    if (IsBusy)
        //        return;

        //    IsBusy = true;
        //    LoginWithGoogleCommand.NotifyCanExecuteChanged();

        //    try
        //    {
        //        var token = await _googleAuthService.SignInWithGoogleAsync();

        //        if (token != null)
        //        {
        //            // Tutaj możesz np. zalogować użytkownika w Supabase:
        //            var session = await _supabase.Client.Auth.SignInWithIdToken(Supabase.Gotrue.Constants.Provider.Google, token);

        //            if (session != null)
        //            {
        //                Session.SetUser(session.User);

        //                //_sessionService.SetUser(session.User);

        //                // Możesz teraz np. ustawić w ViewModel flagę:
        //                //IsLoggedIn = true;
        //                //var LoggedInUserName = user?.Email ?? user?.Id;

        //                //await Shell.Current.GoToAsync(nameof(TripListPage));

        //                await _tripRepository.StartRealtimeAsync();

        //                await _packingItemRepository.StartRealtimeAsync();

        //                await _tripRepository.SyncPendingChangesAsync();

        //                //await LoadData();

        //                var trips = await _tripRepository.GetActiveTripsWithStatsAsync();

        //                foreach (var trip in trips)
        //                {
        //                    await _packingItemRepository.UpdatePendingPackingItems(trip.Trip.LocalTripId, trip.Trip.RemoteTripId);
        //                    await _packingItemRepository.SyncPendingChangesAsync();
        //                }

        //                _tripRepository.TripChanged += OnTripChanged;
        //                //await _packingItemRepository.SyncPendingChangesAsync();
        //            }
        //        }

        //        //await _tripRepository.UnsubscribeFromTripChangesAsync();

        //        //await _packingItemRepository.UnsubscribeFromPackingItemChangesAsync();


        //        await LoadData();
        //    }
        //    catch (Exception ex)
        //    {
        //        // obsługa błędu
        //    }
        //    finally
        //    {
        //        IsBusy = false;
        //        LoginWithGoogleCommand.NotifyCanExecuteChanged();
        //    }
        //}

        public Task DisposeRealtimeAsync()
        {
            if (_subscription != null)
            {
                _subscription.Unsubscribe();
            }

            return Task.CompletedTask;
        }



        private void OnTripChanged(TripDTO trip, string operation)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                switch (operation)
                {
                    case "INSERT":
                        Trips.Add(new TripViewModel(trip));
                        break;
                    case "UPDATE":
                        var existing = Trips.FirstOrDefault(t => t.TripModel.RemoteTripId == trip.RemoteTripId);
                        if (existing != null)
                        {
                            existing.UpdateFromTrip(trip);
                        }
                        //
                        break;
                    case "DELETE":
                        var toRemove = Trips.FirstOrDefault(t => t.TripModel.RemoteTripId == trip.RemoteTripId);
                        if (toRemove != null)
                            Trips.Remove(toRemove);
                        break;
                }
                RefreshTripSchedules(forceSort: true);
            });
        }

        public void RefreshTripSchedules(bool forceSort = false)
        {
            var statusChanged = false;
            foreach (var trip in Trips)
                statusChanged |= trip.RefreshSchedule();

            if (!statusChanged && !forceSort)
                return;

            if (statusChanged)
                _weatherPreloadService.Invalidate();

            var ordered = OrderTrips(Trips).ToList();
            for (var index = 0; index < ordered.Count; index++)
            {
                var currentIndex = Trips.IndexOf(ordered[index]);
                if (currentIndex != index)
                    Trips.Move(currentIndex, index);
            }
            RefreshTripGroups();
        }

        private void RefreshTripGroups()
        {
            var groupIndex = 0;
            foreach (var status in new[] { TripStatus.Current, TripStatus.Upcoming, TripStatus.Completed })
            {
                // Trips without dates stay with the plans, so every trip remains accessible.
                var trips = OrderTrips(Trips.Where(trip =>
                    (trip.Status == TripStatus.Unknown ? TripStatus.Upcoming : trip.Status) == status)).ToList();
                var group = TripGroups.FirstOrDefault(item => item.Status == status);
                if (trips.Count == 0)
                {
                    if (group is not null)
                        TripGroups.Remove(group);
                    continue;
                }

                if (group is null)
                {
                    group = new TripGroup(status);
                    foreach (var trip in trips)
                        group.Add(trip);
                    TripGroups.Insert(groupIndex, group);
                }
                else
                {
                    foreach (var removed in group.Where(trip => !trips.Contains(trip)).ToList())
                        group.Remove(removed);
                    for (var index = 0; index < trips.Count; index++)
                    {
                        var currentIndex = group.IndexOf(trips[index]);
                        if (currentIndex < 0)
                            group.Insert(index, trips[index]);
                        else if (currentIndex != index)
                            group.Move(currentIndex, index);
                    }
                    var currentGroupIndex = TripGroups.IndexOf(group);
                    if (currentGroupIndex != groupIndex)
                        TripGroups.Move(currentGroupIndex, groupIndex);
                }
                groupIndex++;
            }
        }

        private static IOrderedEnumerable<TripViewModel> OrderTrips(IEnumerable<TripViewModel> trips) =>
            trips.OrderBy(x => x.IsCompleted)
                .ThenBy(x => x.IsCompleted ? null : x.TripModel.StartDate)
                .ThenByDescending(x => x.IsCompleted ? x.TripModel.StartDate : null)
                .ThenBy(x => x.Destination, StringComparer.CurrentCultureIgnoreCase);

        private bool _reloadTripsAfterLoad;

        private async Task LoadData(bool forceRefresh = false, bool retry = false)
        {
            if (IsLoading)
            {
                _reloadTripsAfterLoad |= forceRefresh;
                return;
            }

            try
            {
                IsLoading = true;
                HasLoadError = false;

                await Session.TryRecoverSessionAsync(forceRefresh: retry);

                var account = Session.UserId;
                var localAccount = Session.LocalUserId;
                var tripsWithStats = await _tripListPreloadService.GetTripsAsync(forceRefresh);
                if (Session.UserId != account || Session.LocalUserId != localAccount)
                {
                    _reloadTripsAfterLoad = true;
                    return;
                }

                var tripViewModels = new List<TripViewModel>();

                foreach (var item in tripsWithStats)
                {
                    tripViewModels.Add(new TripViewModel(item.Trip)
                    {
                        PackingSummary = item.PackingSummary,
                    });
                }

                var orderedTrips = OrderTrips(tripViewModels);

                Trips.Clear();
                Trips.AddRange(orderedTrips);
                _isLoaded = true;
                _isDirty = false;

            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Trips loading failed: {ex}");
                HasLoadError = true;
            }
            finally
            {
                IsLoading = false;
                if (_reloadTripsAfterLoad)
                {
                    _reloadTripsAfterLoad = false;
                    await LoadData(forceRefresh: true);
                }
            }
        }

        //protected override async Task OnNavigatedToAsync(IDictionary<string, object> query)
        //{
        //    if (Session.IsAuthenticated && !await _tripRepository.IsChannelCreatedAsync())
        //    {
        //        await _tripRepository.StartRealtimeAsync();
        //    }

        //    _tripRepository.TripChanged -= OnTripChanged;
        //    _tripRepository.TripChanged += OnTripChanged;

        //    await LoadData();
        //}

        private bool _isAppearing;
        private bool _isLoaded;
        private bool _isDirty;
        private bool _refreshingCollaboration;

        public async Task RefreshCollaborationAsync()
        {
            if (IsLoading || !_isLoaded || _refreshingCollaboration || !Session.IsAuthenticated)
                return;
            _refreshingCollaboration = true;
            var account = Session.UserId;
            try
            {
                var rows = await _tripListPreloadService.GetTripsAsync(forceRefresh: true);
                if (Session.UserId != account)
                    return;
                var remoteIds = rows.Select(x => x.Trip.RemoteTripId).ToHashSet();
                foreach (var gone in Trips.Where(x => x.TripModel.IsJoinedTrip && !remoteIds.Contains(x.TripModel.RemoteTripId)).ToList())
                    Trips.Remove(gone);
                foreach (var entry in rows)
                {
                    var existing = Trips.FirstOrDefault(x => x.TripModel.RemoteTripId == entry.Trip.RemoteTripId);
                    if (existing is null)
                        Trips.Add(new TripViewModel(entry.Trip) { PackingSummary = entry.PackingSummary });
                    else
                    {
                        existing.UpdateParticipants(entry.Trip);
                        existing.PackingSummary = entry.PackingSummary;
                    }
                }
                RefreshTripSchedules(forceSort: true);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
            finally { _refreshingCollaboration = false; }
        }

        public bool IsLoadingModalActive => Session.GlobalIsBusy;

        public async Task OnAppearingAsync()
        {
            if (Session is INotifyPropertyChanged session)
            {
                session.PropertyChanged -= OnSessionPropertyChanged;
                session.PropertyChanged += OnSessionPropertyChanged;
            }

            RefreshTripCommands();

            if (_isAppearing)
                return;

            _isAppearing = true;

            try
            {
                // Render cached/loaded trips before waiting for a realtime connection.
                if (!_isLoaded || _isDirty)
                {
                    await LoadData(forceRefresh: _isDirty);
                }

                RefreshTripSchedules();

                if (Session.IsAuthenticated)
                {
                    _tripRepository.TripChanged -= OnTripChanged;
                    _tripRepository.TripChanged -= OnTripChangedWhileAway;
                    _tripRepository.TripChanged += OnTripChanged;

                    if (_realtimeTask is null || _realtimeTask.IsCompleted)
                        _realtimeTask = EnsureRealtimeAsync();
                }
            }
            finally
            {
                _isAppearing = false;
            }
        }

        private Task? _realtimeTask;

        private async Task EnsureRealtimeAsync()
        {
            try
            {
                if (!await _tripRepository.IsChannelCreatedAsync())
                    await _tripRepository.StartRealtimeAsync();
            }
            catch (Exception ex)
            {
                // Realtime is optional; it must not delay rendering or navigation.
                System.Diagnostics.Debug.WriteLine($"Trips realtime connection failed: {ex}");
            }
        }

        public override async Task OnNavigatedFromAsync(IDictionary<string, object> query)
        {
            if (Session is INotifyPropertyChanged session)
                session.PropertyChanged -= OnSessionPropertyChanged;

            _tripRepository.TripChanged -= OnTripChanged;
            _tripRepository.TripChanged -= OnTripChangedWhileAway;
            _tripRepository.TripChanged += OnTripChangedWhileAway;
            await _tripRepository.SyncPendingChangesAsync();
        }

        private void OnTripChangedWhileAway(TripDTO trip, string operation)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (operation == "UPDATE" && !trip.IsInTrash && _isLoaded
                    && Trips.Any(x => x.TripModel.RemoteTripId == trip.RemoteTripId))
                    OnTripChanged(trip, operation);
                else
                    _isDirty = true;
            });
        }

        private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ISessionService.GlobalIsBusy))
                MainThread.BeginInvokeOnMainThread(RefreshTripCommands);
        }

        private void RefreshTripCommands()
        {
            OpenTripDetailsCommand.NotifyCanExecuteChanged();
            TrashTripCommand.NotifyCanExecuteChanged();
        }
    }
}
