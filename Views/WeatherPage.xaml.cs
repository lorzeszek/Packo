using Packo.Models.Pages;
using Packo.ViewModels;

namespace Packo.Views
{
    public partial class WeatherPage : BasePage
    {
        private readonly WeatherViewModel _viewModel;
        private bool _active;

        public WeatherPage(WeatherViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            BindingContext = _viewModel;
        }

        protected override async void OnAppearing()
        {
            base.OnAppearing();
            if (_active) return;
            _active = true;
            Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
            await _viewModel.OnAppearingAsync();
        }

        protected override void OnDisappearing()
        {
            _active = false;
            Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
            base.OnDisappearing();
        }

        private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e) =>
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                if (_active) await _viewModel.OnConnectionChangedAsync();
            });

        private async void OnRetryRequested(object? sender, EventArgs e) =>
            await _viewModel.RetryLoadCommand.ExecuteAsync(null);

        private async void OnBackRequested(object? sender, EventArgs e) =>
            await Shell.Current.GoToAsync("//TripList");
    }
}
