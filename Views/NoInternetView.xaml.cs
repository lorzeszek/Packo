namespace Packo.Views;

public partial class NoInternetView : ContentView
{
    public static readonly BindableProperty HintProperty = BindableProperty.Create(nameof(Hint), typeof(string), typeof(NoInternetView));
    public static readonly BindableProperty BackTextProperty = BindableProperty.Create(nameof(BackText), typeof(string), typeof(NoInternetView));

    public string Hint { get => (string)GetValue(HintProperty); set => SetValue(HintProperty, value); }
    public string BackText { get => (string)GetValue(BackTextProperty); set => SetValue(BackTextProperty, value); }
    public event EventHandler? RetryRequested;
    public event EventHandler? BackRequested;

    public NoInternetView()
    {
        InitializeComponent();
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsVisible)) ResetFeedback();
        };
    }

    internal void SetCompact() => Artwork.HeightRequest = 124;

    internal void UpdateConnection(bool online)
    {
        ConnectedIcon.IsVisible = OnlineHint.IsVisible = online;
        RetryFeedback.IsVisible = false;
        Illustration.IsVisible = HintLabel.IsVisible = !online;
        TitleLabel.SetBinding(Label.TextProperty, new Binding(online ? "[BackOnline]" : "[NoInternetTitle]",
            source: Services.LocalizationResourceManager.Instance));
    }

    private void ResetFeedback()
    {
        RetryFeedback.IsVisible = false;
        HintLabel.IsVisible = !OnlineHint.IsVisible;
    }

    private void OnRetryClicked(object? sender, EventArgs e)
    {
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            HintLabel.IsVisible = false;
            RetryFeedback.IsVisible = true;
            SemanticScreenReader.Default.Announce(RetryFeedback.Text);
            return;
        }

        RetryRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnBackClicked(object? sender, EventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
}
