using CommunityToolkit.Maui.Extensions;
using CommunityToolkit.Maui.Views;
using Packo.Models;
using Packo.Services;

namespace Packo.Popups;

public partial class TripPlaceDetailsPopup : Popup
{
    private readonly TripPlace _place;
    private bool _closing;
    private static LocalizationResourceManager Strings => LocalizationResourceManager.Instance;

    private TripPlaceDetailsPopup(Page page, TripPlace place, TripPlacePhotoPreview preview)
    {
        InitializeComponent();
        _place = place;
        PopupCard.WidthRequest = Math.Min(640, Math.Max(240, page.Width - 40));
        PopupCard.MaximumWidthRequest = 640;
        PopupCard.MaximumHeightRequest = Math.Max(280, page.Height * 0.85);
        PreviewImage.MaximumHeightRequest = Math.Min(400, Math.Max(160, page.Height * 0.45));
        NameLabel.Text = string.IsNullOrWhiteSpace(place.Name) ? Strings["PlacesSavedGoogle"] : place.Name;
        // Reuse the thumbnail's exact bytes. Opening this popup has no API dependency.
        PreviewImage.Source = ImageSource.FromStream(() => new MemoryStream(preview.Bytes, writable: false));
        SemanticProperties.SetDescription(PreviewImage, NameLabel.Text);
        foreach (var attribution in preview.Photo.Attributions ?? []) AddAttribution(attribution);
        if (TripPlace.WebUri(preview.Photo.SourceUrl) is { } source)
            AddAttribution(new(Strings["PlacesPhotoSource"], source.AbsoluteUri));
        Closed += (_, _) => PreviewImage.Source = null;
    }

    public static async Task ShowAsync(Page page, TripPlace place, TripPlacePhotoPreview preview) =>
        await page.ShowPopupAsync(new TripPlaceDetailsPopup(page, place, preview));

    private void AddAttribution(PlaceAttribution attribution)
    {
        var label = new Label { Text = attribution.Name, FontSize = 12 };
        label.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#1F1F1F"), Colors.White);
        if (TripPlace.WebUri(attribution.Url) is { } uri)
        {
            label.TextDecorations = TextDecorations.Underline;
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await OpenAsync(uri);
            label.GestureRecognizers.Add(tap);
        }
        Attributions.Children.Add(label);
    }

    private async void OnMapClicked(object? sender, EventArgs e) => await OpenAsync(_place.MapUri);
    private static async Task OpenAsync(Uri uri)
    {
        if (!await NoInternetPopup.EnsureOnlineAsync()) return;
        try { await Launcher.Default.OpenAsync(uri); } catch { }
    }

    private async void OnCloseClicked(object? sender, EventArgs e)
    {
        if (_closing) return;
        _closing = true;
        PreviewImage.Source = null;
        await CloseAsync();
    }
}
