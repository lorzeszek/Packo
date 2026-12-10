global using Microsoft.Maui.Controls;
global using Microsoft.Maui.Graphics;
global using Microsoft.Maui.Storage;
global using Microsoft.Maui.ApplicationModel;

namespace Microsoft.Maui.Controls
{
    public enum AppTheme { Unspecified, Light, Dark }

    public sealed class AppThemeChangedEventArgs(AppTheme theme) : EventArgs
    {
        public AppTheme RequestedTheme => theme;
    }

    // Only the platform boundary is simulated; the palette, manager and option model are production code.
    public sealed class Application
    {
        private AppTheme _userTheme;
        private AppTheme _platformTheme = AppTheme.Light;
        public static Application? Current { get; set; }
        public Dictionary<string, object> Resources { get; } = [];
        public event EventHandler<AppThemeChangedEventArgs>? RequestedThemeChanged;
        public AppTheme RequestedTheme => _userTheme == AppTheme.Unspecified ? _platformTheme : _userTheme;
        public AppTheme UserAppTheme
        {
            get => _userTheme;
            set { var previous = RequestedTheme; _userTheme = value; NotifyThemeChanged(previous); }
        }
        public AppTheme PlatformTheme
        {
            set { var previous = RequestedTheme; _platformTheme = value; NotifyThemeChanged(previous); }
        }
        private void NotifyThemeChanged(AppTheme previous)
        {
            if (previous != RequestedTheme)
                RequestedThemeChanged?.Invoke(this, new(RequestedTheme));
        }
    }
}

namespace Microsoft.Maui.Storage
{
    public static class Preferences
    {
        private static readonly Dictionary<string, string> Values = [];
        public static string Get(string key, string fallback) => Values.GetValueOrDefault(key, fallback);
        public static void Set(string key, string value) => Values[key] = value;
    }
}

namespace Microsoft.Maui.ApplicationModel
{
    public static class MainThread
    {
        public static void BeginInvokeOnMainThread(Action action) => action();
    }
}
