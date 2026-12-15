using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Packo.Interfaces;
using Packo.Messages;
using Packo.Popups;
using Packo.Repositories.Interfaces;
using Packo.Services.Interfaces;
using Packo.Services;

namespace Packo.ViewModels
{
    public partial class ShellHeaderViewModel : BaseViewModel
    {
        //private readonly ISessionService _sessionService;
        //private readonly IGoogleAuthService _googleAuthService;
        //private readonly ISupabaseService _supabaseService;

        //public ISessionService Session => _sessionService;

        //public IRelayCommand LoginWithGoogleCommand => new AsyncRelayCommand(LoginWithGoogle);
        public IAsyncRelayCommand LoginWithGoogleCommand { get; }

        public IRelayCommand LogoutCommand => new AsyncRelayCommand(Logout);

        public ShellHeaderViewModel(ILocalUserService localUserService, ISupabaseService supabase, ISessionService sessionService, IPackingItemRepository packingItemRepository, ITripRepository tripRepository, IGoogleAuthService googleAuthService) : base(localUserService, supabase, sessionService, packingItemRepository, tripRepository, googleAuthService)
        {

            LoginWithGoogleCommand = new AsyncRelayCommand(LoginWithGoogle, () => !Session.GlobalIsBusy);

        }
        //public ShellHeaderViewModel(ISessionService sessionService, IGoogleAuthService googleAuthService, ISupabaseService supabaseService)
        //{
        //    _sessionService = sessionService;
        //    _googleAuthService = googleAuthService;
        //    _supabaseService = supabaseService;
        //}

        //private void SetBusy(bool isBusy)
        //{
        //    MainThread.BeginInvokeOnMainThread(() =>
        //    {
        //        Session.GlobalIsBusy = isBusy;
        //        LoginWithGoogleCommand.NotifyCanExecuteChanged();
        //    });
        //}

        private async Task LoginWithGoogle()
        {
            if (!await NoInternetPopup.EnsureOnlineAsync() || Session.GlobalIsBusy || Session.IsAuthenticated)
                return;

            var receivedCredential = false;
            try
            {
                SetBusy(true, LoginWithGoogleCommand);

                var token = await _googleAuthService.SignInWithGoogleAsync();
                if (string.IsNullOrWhiteSpace(token))
                    return;
                receivedCredential = true;

                var authSession = await _supabase.Client.Auth.SignInWithIdToken(Supabase.Gotrue.Constants.Provider.Google, token);
                if (authSession?.User is null)
                    throw new InvalidOperationException("No sign-in session was returned.");

                await Session.SetAuthenticatedUserAsync(authSession.User, attachGuestDrafts: true);

                await _tripRepository.StartRealtimeAsync();
                await _packingItemRepository.StartRealtimeAsync();

                // Sync trips first (this now persists RemoteTripId into local storage)
                await _tripRepository.SyncPendingChangesAsync();

                // Now packing items can be synced once (their pending rows should already contain RemoteTripId)
                await _packingItemRepository.SyncPendingChangesAsync();

                WeakReferenceMessenger.Default.Send(new LoginCompletedMessage());
                await Shell.Current.GoToAsync("//TripList");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Google login: {ex.GetType().Name}");
                // Closing the native credential picker is not a failed server sign-in.
                if (receivedCredential && !Session.IsAuthenticated)
                {
                    var strings = LocalizationResourceManager.Instance;
                    await ConfirmPopup.ShowMessageAsync(strings["Login"], strings["SignInFailed"]);
                }
            }
            finally
            {
                SetBusy(false, LoginWithGoogleCommand);
            }
        }

        private async Task Logout()
        {
            try
            {
                var confirmed = await ConfirmPopup.AskAsync(
                    LocalizationResourceManager.Instance["LogoutConfirmTitle"],
                    LocalizationResourceManager.Instance["LogoutConfirmMessage"]);

                if (confirmed)
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        Session.GlobalIsBusy = true;
                        LoginWithGoogleCommand.NotifyCanExecuteChanged();
                    });

                    await _tripRepository.UnsubscribeFromTripChangesAsync();
                    await _packingItemRepository.UnsubscribeFromPackingItemChangesAsync();
                    await Session.SwitchToGuestAsync();

                    WeakReferenceMessenger.Default.Send(new LogoutCompletedMessage());
                    await Shell.Current.GoToAsync("//TripList");
                }
            }
            catch (Exception ex)
            {
                // Handle error
            }
            finally
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    Session.GlobalIsBusy = false;
                    LoginWithGoogleCommand.NotifyCanExecuteChanged();
                });
            }
        }
    }
}
