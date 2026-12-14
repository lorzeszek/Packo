# Places checks

Run from the repository root:

```powershell
dotnet run --project Tests/Places/Places.csproj
node Tests/Places/gateway-checks.mjs
node Tests/Reminders/Database/places-quota-checks.mjs
node Tests/Reminders/Database/premium-checks.mjs
```

These use the production SQLite repository, view model, gateway client, Edge Function
handler and quota migration with local fixtures. They check offline labels/notes,
restart/account isolation, offline manual-place editing, rediscovery after removal,
saved-only search exclusions, legacy history compatibility, atomic offline list clearing,
cancellation races, Google storage sanitization, stable
map IDs, on-demand website/photo calls, bearer verification, Pro field masks, quota
authorization, cooldowns and daily caps. No live account or paid Google requests are used.
Premium checks also cover expiring grants, lifetime Demo limits, monthly Premium
usage, RLS, server-side enforcement and late status responses after account changes.
Settings status checks cover manual grant/revocation labels, neutral unverified
access, and cancelled requests finishing after the screen has been reopened.
Premium refresh checks retain the last verified account display during loading
and network failures and assert that no payment-offer notification flashes.
Offer checks cover the annual savings calculation and plan selection without a
purchase. Batch checks cover 20/10/empty results, repeated clicks, local save/remove
updates, invalidation after removing an excluded place and quota/rate limits.
Free search exhaustion shows a localized message and Premium action. Other quota
stops preserve local edits and previously loaded names silently; non-limit service
failures still report the failed action. Database checks cover the upgrade from
three to five lifetime searches without resetting usage, including redeployment.
Counter checks use verified account balances, refresh after discovery, reuse through
cached batches and trip navigation, zero-balance offers, Premium and account changes.
Session/UI checks cover trip navigation and page recreation without extra searches,
account/restart cache clearing, visible suggestion counts, rapid/stale Save taps,
legacy duplicate repair, visited-first/unvisited-first and alphabetical sorting.
Alphabetical checks cover sorting independently in each visited-status group,
moving between groups after toggling visited, and note edits preserving place names.
Photo checks cover two references with independent credits, legacy single-photo
responses, cancellation during cooldown, and no automatic retry of quota failures.
Thumbnail checks cover metadata delivered with search, sequential visible-only
transfers, replacing queued offscreen work, reusing the same bytes and credits,
offline gating, stopping after quota failures, stale responses after reset,
reuse through save/tab refresh, and excluding photo metadata from SQLite.
They also cover a broken image followed by successful images, stopping after
three consecutive upstream failures, silent quota exhaustion and hiding unloaded
photos instead of showing a reserved frame or placeholder.
The legacy two-photo endpoint is retained for older clients; the current popup
only displays an already downloaded thumbnail and performs no API calls.
Saved-name checks cover cold-start restoration by ID, no discovery/photo requests,
session/cross-trip reuse without sharing personal notes, offline/reconnection,
unchanged SQLite storage, partial quota failures and retries of only unresolved IDs.
Late responses after navigation/clearing cannot recreate saved entries. The gateway
checks the minimal name field mask and enforces the existing details allowance.
Preload checks cover startup/sync coalescing, immediate reuse in Saved, cross-trip
ID deduplication, trip/account/trash/orphan filtering, current-trip priority,
offline/guest/busy/suspended states, quota stops, removing queued IDs, shared
request cancellation, and late responses after switching accounts. TripDetails
and PackingDeletion suites also validate the trip-list preload integration.

The quota checks use the existing `@electric-sql/pglite` dependency under
`Tests/Reminders/Database`; install that package's dependencies if not already present.

For deployment and a signed-in device smoke test, see
[the Places deployment guide](../../Deployment/Places/README.md).
