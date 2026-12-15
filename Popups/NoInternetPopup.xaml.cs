using CommunityToolkit.Maui.Extensions;
using CommunityToolkit.Maui.Views;

namespace Packo.Popups;

public partial class NoInternetPopup : Popup<bool>
{
    private static bool _showing;

    private NoInternetPopup(Page page)
    {
        InitializeComponent();
        Card.WidthRequest = PopupCardSizing.GetWidth(page);
        // The popup card's margin counts toward its maximum height.
        Card.MaximumHeightRequest = page.Height > 40 ? Math.Min(448, page.Height - 40) : 448;
        Offline.SetCompact();
        Offline.RetryRequested += async (_, _) => await CompleteAsync(true);
        Offline.BackRequested += async (_, _) => await CompleteAsync(false);
    }

    // Keep the original action suspended. Reconnecting alone must never submit it.
    public static async Task<bool> EnsureOnlineAsync()
    {
        if (_showing) return false;
        if (Connectivity.Current.NetworkAccess == NetworkAccess.Internet) return true;

        var page = Shell.Current.CurrentPage;
        var popup = new NoInternetPopup(page);
        _showing = true;
        Connectivity.Current.ConnectivityChanged += popup.OnConnectivityChanged;
        try
        {
            var result = await page.ShowPopupAsync<bool>(popup);
            // Android Back and outside taps dismiss the popup without a bool result.
            return !result.WasDismissedByTappingOutsideOfPopup && result.Result && Shell.Current.CurrentPage == page
                && Connectivity.Current.NetworkAccess == NetworkAccess.Internet;
        }
        finally
        {
            Connectivity.Current.ConnectivityChanged -= popup.OnConnectivityChanged;
            _showing = false;
        }
    }

    private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e) =>
        MainThread.BeginInvokeOnMainThread(() => Offline.UpdateConnection(e.NetworkAccess == NetworkAccess.Internet));

    private async Task CompleteAsync(bool retry)
    {
        if (!IsEnabled) return;
        IsEnabled = false;
        await CloseAsync(retry);
    }
}
