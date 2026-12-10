using System.Diagnostics;
using System.Reflection;
using Microsoft.Maui;
using Microsoft.Maui.Animations;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;
using Microsoft.Maui.Graphics;
using Packo.Views;

var dispatcher = new TestDispatcher();
DispatcherProvider.SetCurrent(new TestDispatcherProvider(dispatcher));
var ticker = new TestTicker();
using var animationManager = new AnimationManager(ticker);
var context = new MauiContext(new TestServices(animationManager, dispatcher));
var accent = Color.FromArgb("#A85D3C");
var label = new TripStatusLabel { Text = "Your trip starts soon", IsStartingSoon = true, AccentTextColor = accent };
var page = new ContentPage { Content = label };
label.Handler = new TestViewHandler(context, label);

// Deliver real MAUI lifecycle events without a native renderer. IsLoaded's native
// getter is deliberately unavailable, as can happen while Loaded is being delivered.
RaiseLifecycle(label, "SendLoaded");
Check(!label.AnimationIsRunning("TripStartingSoonPulse"), "Animation startup waits for the Loaded event to finish");
dispatcher.Flush();
Check(label.AnimationIsRunning("TripStartingSoonPulse"), "A loaded soon label starts its animation even before the native IsLoaded getter is ready");

var samples = new List<(double Time, Color Color)>();
var clock = Stopwatch.StartNew();
while (clock.ElapsedMilliseconds < 4200)
{
    Thread.Sleep(16);
    ticker.Fire?.Invoke();
    samples.Add((clock.Elapsed.TotalMilliseconds, label.TextColor));
}
foreach (var peak in new[] { 1000, 3000 })
    Check(samples.Where(sample => Math.Abs(sample.Time - peak) < 100)
        .Max(sample => Difference(sample.Color, accent)) >= 40,
        $"The whole text visibly brightens around {peak / 1000} seconds, including the repeated cycle");
foreach (var trough in new[] { 2000, 4000 })
    Check(samples.Where(sample => Math.Abs(sample.Time - trough) < 100)
        .Min(sample => Difference(sample.Color, accent)) < 4,
        $"The text returns to its ordinary accent around {trough / 1000} seconds");
Check(samples.All(sample => sample.Color.Alpha == 1) && label.Opacity == 1,
    "The text stays fully visible throughout the pulse");

var window = new Window(page) { Parent = new Application() };
((IPageController)page).SendAppearing();
dispatcher.Flush();
((IPageController)page).SendDisappearing();
Check(!label.AnimationIsRunning("TripStartingSoonPulse") && label.TextColor.Equals(accent),
    "Leaving the page stops the animation and restores the accent");
((IPageController)page).SendAppearing();
dispatcher.Flush();
Check(label.AnimationIsRunning("TripStartingSoonPulse"), "Returning to the page restarts the pulse");

label.IsStartingSoon = false;
Check(!label.AnimationIsRunning("TripStartingSoonPulse") && label.TextColor.Equals(Color.FromArgb("#5D514B")),
    "Starting the trip stops the pulse immediately and restores the ordinary status color");
label.IsStartingSoon = true;
Check(label.AnimationIsRunning("TripStartingSoonPulse"), "A recycled label can animate a different upcoming trip");
RaiseLifecycle(label, "SendUnloaded");
Check(!label.AnimationIsRunning("TripStartingSoonPulse"), "Unloading a tile stops its animation");
RaiseLifecycle(label, "SendLoaded");
RaiseLifecycle(label, "SendUnloaded");
dispatcher.Flush();
Check(!label.AnimationIsRunning("TripStartingSoonPulse"), "Queued startup cannot restart an unloaded label");

var paleAccent = Color.FromArgb("#C7A6EE");
label.AccentTextColor = paleAccent;
RaiseLifecycle(label, "SendLoaded");
dispatcher.Flush();
var palePeak = 0.0;
clock.Restart();
while (clock.ElapsedMilliseconds < 1100)
{
    Thread.Sleep(16);
    ticker.Fire?.Invoke();
    palePeak = Math.Max(palePeak, Difference(label.TextColor, paleAccent));
}
Check(palePeak >= 50, "Pale dark-theme accents also produce a clearly visible change in text color");
RaiseLifecycle(label, "SendUnloaded");

static void RaiseLifecycle(VisualElement element, string name) => typeof(VisualElement)
    .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(bool)], null)!
    .Invoke(element, [false]);
static double Difference(Color first, Color second) => 255 * Math.Max(
    Math.Abs(first.Red - second.Red), Math.Max(Math.Abs(first.Green - second.Green), Math.Abs(first.Blue - second.Blue)));
static void Check(bool passed, string message)
{
    if (!passed) throw new Exception(message);
    Console.WriteLine($"PASS: {message}");
}

sealed class TestServices(IAnimationManager animations, IDispatcher dispatcher) : IServiceProvider
{
    public object? GetService(Type type) => type == typeof(IAnimationManager) ? animations
        : type == typeof(IDispatcher) ? dispatcher : null;
}
sealed class TestTicker : ITicker
{
    public bool IsRunning { get; private set; }
    public bool SystemEnabled => true;
    public int MaxFps { get; set; } = 60;
    public Action? Fire { get; set; }
    public void Start() => IsRunning = true;
    public void Stop() => IsRunning = false;
}
sealed class TestDispatcherProvider(IDispatcher dispatcher) : IDispatcherProvider
{
    public IDispatcher GetForCurrentThread() => dispatcher;
}
sealed class TestDispatcher : IDispatcher
{
    private readonly Queue<Action> _pending = new();
    public bool IsDispatchRequired => false;
    public bool Dispatch(Action action) { _pending.Enqueue(action); return true; }
    public bool DispatchDelayed(TimeSpan delay, Action action) => throw new NotSupportedException();
    public IDispatcherTimer CreateTimer() => throw new NotSupportedException();
    public void Flush() { while (_pending.TryDequeue(out var action)) action(); }
}
sealed class TestViewHandler(IMauiContext context, IView view) : IViewHandler
{
    public IMauiContext MauiContext { get; private set; } = context;
    public IView VirtualView { get; private set; } = view;
    IElement IElementHandler.VirtualView => VirtualView;
    public object PlatformView { get; } = new();
    public object ContainerView => PlatformView;
    public bool HasContainer { get; set; }
    public void SetMauiContext(IMauiContext value) => MauiContext = value;
    public void SetVirtualView(IElement value) => VirtualView = (IView)value;
    public void UpdateValue(string property) { }
    public void Invoke(string command, object? args = null) { }
    public void DisconnectHandler() { }
    public Size GetDesiredSize(double width, double height) => Size.Zero;
    public void PlatformArrange(Rect frame) { }
}
