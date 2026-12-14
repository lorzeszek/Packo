# Google Places pilot

The app calls the `trip-places` Supabase Edge Function. The Google key stays in
the existing project's `GOOGLE_PLACES_API_KEY` Edge Function secret.

## Deploy

1. Enable **Places API (New)** and billing in the Google Cloud project.
2. Restrict a separate server key to **Places API (New)**. Store it as the Supabase
   secret `GOOGLE_PLACES_API_KEY`; do not add it to the app or `appsettings.json`.
3. Run `supabase login` locally. With Supabase CLI 3, from the repository root run:

   ```powershell
   ./Deployment/Places/deploy.ps1
   ```

   This applies `Database/Migrations/20261122_add_places_quota.sql` followed by
   `Database/Migrations/20261122_describe_places_limits.sql`, then
   `Database/Migrations/20261124_add_premium_pilot.sql`, then
   `Database/Migrations/20261214_update_free_places_search_limit.sql`, and deploys
   only `trip-places`, using API-based bundling without Docker. It does not push the
   repository's older migrations or delete any other functions. The script defaults
   to the same project as `SupabaseService.ProjectUrl`.

If using the Dashboard instead, execute the four migrations in that order in the SQL Editor and
deploy `supabase/functions/trip-places/index.ts` with its `handler.mjs` module.
Gateway JWT verification is disabled in `supabase/config.toml` because the handler
validates each bearer token with Supabase Auth, rejecting anonymous users before
any Google request. Disabling that gateway check does not make the endpoint public.

## Behavior and costs

Demo/Premium access is enforced by the server before these daily safety caps.
See [Premium pilot setup](../Premium/README.md) for manual grants, expiry, plan
allowances, and the Google Play integration still needed before accepting payments.

- Only explicitly requested discovery calls use Text Search Pro. The response has
  at most 20 unsaved results from a single Google page; discovery is not run on startup.
  The app session retains that batch in memory, including an empty successful
  response. Repeated clicks reuse it without paid API calls. Saving entries hides
  them locally, and removing entries from this batch restores them locally. Removing
  a previously saved place excluded from the original request permits one refresh.
  Removing a manual place does not invalidate Google results. No permanent seen-place
  history or on-disk Google content cache is maintained. A shared in-memory cache
  restores results when switching trips or recreating pages (up to 32 recent
  trip/language/destination combinations). Closing the process or switching accounts
  clears this cache; a new destination/language also requires a fresh fetch. The 20-result selection is
  not a count or complete inventory of all attractions in a town.
- Opening Saved online automatically restores any missing Google names by stored
  place ID. The `summary` action requests only `id,displayName,attributions` and
  debits the existing **details** plan/daily allowance once per fetched ID. It does
  not run Text Search or download photos/websites. Names are reused from a shared,
  account/language-scoped RAM cache (up to 512 places) across trips until app close.
  No plan allowances were increased or bypassed. Large lists can therefore stop
  partway through when the existing details allowance is exhausted.
  Name loading remains editable, stops at a quota/network failure and is cancelled
  on navigation, tab changes, offline mode or clearing Saved. The compact screen
  restores names automatically, without a manual reload button or status row.
  Offline/storage explanations and quota warnings do not occupy the header.
  Retry requests only
  unresolved names. A short details cooldown is retried once without another
  debit for the rejected attempt. Thumbnail transfers use the separate photo
  allowance and do not interrupt saved-name restoration.
  Startup, trip-list refresh and synchronization also warm missing names in the
  background without delaying startup/sync. Only Saved IDs from existing trips
  owned by the current local account are used; trash/orphan rows are skipped,
  current/upcoming trips take priority, and duplicate IDs are fetched once.
  The background scanner re-reads local Saved IDs between requests so removing
  a list removes queued work. Offline/guest/busy/stopped-app states do not start
  optional warming.
  A shared in-flight request is reused by background work and Saved; cancelling
  one subscriber does not cancel another subscriber's request. Account changes
  cancel pending work and reject stale responses. Existing details caps still
  apply, so work is moved earlier rather than receiving an extra allowance.
- Search requests `places.photos` (still Text Search Pro) and returns only the
  first valid photo reference per place, with its author credits and source link.
  It does not download images or issue additional Place Details requests.
- Visible suggestion cards load one image each in the background after layout,
  sequentially and after a short scrolling debounce. Offscreen queued work is
  replaced when the viewport changes. Saved cards only reuse existing images.
  Each transfer consumes the existing photo allowance; limits are unchanged.
  Daily/plan limits stop passive loading silently. A thumbnail appears only after
  its bytes have loaded; absent/failed/limited photos have no reserved frame,
  placeholder icon, warning or passive Premium upsell. One broken image is skipped
  without retrying its paid request;
  three consecutive image failures stop the queue. Network/auth failures stop
  immediately. Limits remain shared across all trips.
  Thumbnails occupy at most 112 x 80 device-independent units. The existing
  640 x 400 maximum image is reused from RAM for enlargement, including offline;
  tapping a thumbnail never requests another image, details or larger version.
  Photo memory is bounded at 12 MiB per page and cleared on trip/account changes.
  Both responses and image transfers use `Cache-Control: no-store`; no URI image
  source or disk cache is used. The larger preview shows author/source links and
  a Google Maps action for the full gallery. The legacy two-photo details response
  remains supported by the endpoint for older installed clients.
  Deploy the updated `trip-places` function to enable metadata on new searches;
  older responses without a thumbnail continue to display text cards normally.
- `websiteUri` uses a separate Place Details Enterprise call, only on a website tap.
- Google Places data is not sent to the app's AI provider. The server queries the
  destination directly and displays Google's returned names and addresses.
- Exhausting the five free, per-account lifetime searches shows an explanation and
  a **Get Premium** button. Other quota and rate limits quietly stop discovery,
  saved-name loading and website lookups. Other failed user
  actions retain their error feedback.

Daily pilot caps, in UTC:

| Action | Per account | Whole endpoint |
| --- | ---: | ---: |
| Search | 10 | 100 |
| Details | 20 | 100 |
| Photo | 10 | 20 |
| Website | 10 | 20 |

The PostgreSQL quota RPC serializes each shared counter and enforces a 2-second
cooldown per account/action. Only `service_role` may call it. A missing migration,
missing secret, or failed quota check prevents Google calls. Failed upstream calls
still consume a reservation to prevent error loops from bypassing limits.
The response identifies the action and whether a daily cap belongs to the account
or project. A 2-second cooldown and Google upstream throttling have separate error
codes. Rejected reservations do not debit usage. The diagnostics migration preserves
all counters and budgets, and daily caps reset at midnight UTC. A photo limit leaves
already loaded place details and the Maps action available.
These caps cover this endpoint only, not other API keys or applications sharing
the Google billing account. Monthly free limits and pricing still follow Google.

## Storage and offline behavior

Google place IDs and the user's own labels, notes, and visited status are stored in
SQLite. Google business names, addresses, coordinates, website URLs, photos, photo
references and attributions are never persisted by the new integration. Full Google
cards are kept in memory while browsing. Opening Saved online restores missing
names by ID automatically, including on reconnect. A cold offline app still has
only the saved IDs and user-authored labels/notes; a successful name restore makes
names available offline for the rest of that app session. Restoring names never
writes Google content back into SQLite.
The "My note" action edits only the user's note in a compact dialog with a
read-only place name. Legacy custom labels remain stored as offline fallbacks;
when a fetched place name is available it takes precedence over those labels.
Saving a suggestion hides it locally and is idempotent even for queued taps.
Saved lists default to unvisited first, with visited-first and A–Z/Z–A options.
Alphabetical modes sort separately within unvisited and visited groups, always
keeping the visited group below the unvisited group.
The selected sort is remembered for that trip during the current app session.

Existing manually entered and Wikipedia-based saved places are preserved. The new
context-key prefix invalidates previous discovery sets without deleting saved data.
This pilot does not synchronize saved places across devices or create a shared cache
of Google results. Usage tables contain application counters only and expire after
35 days; deleting an Auth account cascades its personal counters.

Before public release, make the app's terms/privacy documents available and include
the Google-required notices. Google Maps text attribution is shown on compact mobile
cards and details; returned third-party and photo attributions have source links.

References: [Places storage and attribution policies](https://developers.google.com/maps/documentation/places/web-service/policies),
[EEA permitted uses](https://cloud.google.com/terms/maps-platform/eea-places-api-permitted-uses),
[photo requests](https://developers.google.com/maps/documentation/places/web-service/place-photos).
