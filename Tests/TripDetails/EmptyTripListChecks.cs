using Packo.Models.DTO;
using Packo.Repositories.Models;
using Packo.Services.Interfaces;
using Packo.ViewModels;

internal static class EmptyTripListChecks
{
    public static async Task RunAsync()
    {
        var session = new ChangingSession();
        var preload = new DelayedPreload();
        var list = new TripListViewModel(null!, null!, session, null!, new LocalTripLookup(), null!, preload, null!);
        var loading = list.OnAppearingAsync();
        Check(list.IsLoading && !list.ShowEmptyState, "Trips do not show the first-trip invitation before loading finishes");
        session.UserId = null;
        session.LocalUserId = "guest";
        await list.RetryLoadCommand.ExecuteAsync(null);
        preload.First.SetResult([new(new TripDTO { LocalUserId = "account", Destination = "Private trip" }, "0 / 0")]);
        await loading;
        Check(preload.Requests == 2 && list.ShowEmptyState && !list.HasTrips && list.Trips.Count == 0 && !list.IsLoading,
            "Logout during an in-flight Trips load queues a guest reload and displays the empty invitation without old account data");
    }
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
    private sealed class ChangingSession : ISessionService
    {
        public string? UserId { get; set; } = "account";
        public string LocalUserId { get; set; } = "account";
        public bool GlobalIsBusy { get; set; }
    }
    private sealed class DelayedPreload : ITripListPreloadService
    {
        public int Requests;
        public TaskCompletionSource<IReadOnlyList<TripWithStats>> First = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<TripWithStats>> GetTripsAsync(bool forceRefresh = false)
            => ++Requests == 1 ? First.Task : Task.FromResult<IReadOnlyList<TripWithStats>>([]);
        public Task PrefetchAsync() => Task.CompletedTask;
        public void Invalidate() { }
    }
}
