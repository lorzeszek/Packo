using System.ComponentModel;

namespace Packo.Services.Interfaces
{
    public interface ISessionService
    {
        string? LocalUserId { get; }
        string? UserId => LocalUserId;
        bool GlobalIsBusy { get; }
        bool IsAuthenticated => true;
    }
}

namespace Packo.Services
{
    public sealed class LocalizationResourceManager : INotifyPropertyChanged
    {
        public static LocalizationResourceManager Instance { get; } = new();
        public event PropertyChangedEventHandler? PropertyChanged;
        public string CurrentLanguage { get; private set; } = "pl";
        public string this[string key] => key switch
        {
            "PlacesSavedCount" => "Zapisane · {0}", "PlacesSuggestionsCount" => "Propozycje · {0}", "PremiumRemaining" => "{0} of {1}",
            "PremiumTodayRemaining" => "Today: {0}", _ => key
        };
        public void SetLanguage(string language)
        {
            CurrentLanguage = language;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }
}
