# Demo / Premium pilot

This version implements server-enforced access and manual, expiring Premium grants.
It does not sell subscriptions, collect payments, or renew a manual grant. The app
shows a marketing offer under **Settings → Get Premium**. Exhausting the five free
place searches shows a localized explanation and a **Get Premium** button. Active access has a compact status and
refresh action; detailed counters and renewal explanations are not shown on the offer.
The offer preview uses 14.99 PLN/month and 99.99 PLN/year, with annual billing
selected initially. Its 44% savings compare against twelve monthly payments
(179.88 PLN); the annual equivalent is 8.33 PLN/month. These are draft display prices,
not live Google Play products. Plan selection and the CTA cannot purchase anything.
The CTA displays a preview notice. Before launch, replace draft prices with localized
Google Play product details. Ad removal is explicitly marked planned.
Only online place discovery, photo previews and website lookups consume allowances.
The Places screen displays **Free searches left: N** for verified Demo accounts,
shared across all trips and refreshed from the server after a discovery request.
Reusing a cached batch does not spend another search. Premium accounts hide this counter.
Saved places, manual editing, notes and the existing light/dark/system themes stay free.
Additional color themes and fonts require verified, unexpired Premium access.
Free users can select only Warm and Open Sans; light/dark/system appearance stays free.
Logout and Premium expiry apply these defaults without deleting the saved appearance
preferences. A verified Premium grant restores the saved appearance.
The app allows three active/upcoming trips on the free plan; completed trips are
unlimited. The local repository enforces this during creation and rescheduling in
the same SQLite transaction as the save, including offline drafts. The Trips action
also checks before opening the form. Trip time zones determine when a slot is freed.
Existing trips remain accessible and editable if Premium ends while over the limit.
This client-side limit does not add a Supabase trip policy or change invite acceptance.

## Deploy

`Deployment/Places/deploy.ps1` applies the two existing Places migrations, then
`Database/Migrations/20261124_add_premium_pilot.sql`, then
`Database/Migrations/20261214_update_free_places_search_limit.sql`, then deploys `trip-places`.
For an existing Premium deployment, apply only the 20261214 migration. The existing
function reads the updated limit from the table; it needs no code change. This increases
Demo search access from three to five lifetime requests without resetting any counters.
No other migrations or functions need to be pushed. Build the updated app to see
the new plan messages and Premium screen. Existing daily counters are preserved.

## Give a tester Premium

The tester must first sign into the app, creating an entry in Supabase Auth.
In **Supabase → SQL Editor**, run this as the project administrator:

```sql
select packo_private.grant_premium_by_email('tester@example.com', 30);
```

Replace the address and number of days. This looks up the existing Auth UUID and
upserts a `manual` row in `public.user_entitlements`. The email is not stored in
the entitlement table. Granting again sets expiry to that many days from now; it
does not reset usage or modify a future Google Play entitlement.

Alternatively, insert/edit `public.user_entitlements` through Table Editor using
the UUID from **Authentication → Users**, `source = manual`, a `valid_from` and a
later `valid_until`. Dates are timestamps with timezone. A grant is active only
when `valid_from <= now() < valid_until` and `revoked_at` is null.

Settings checks access on entry, reconnection and account changes. An active grant
shows **Your Premium** with its validity date; verified Demo accounts see
**Get Premium**. These read-only checks do not spend Places allowances. The tester
can also open Premium and tap **Refresh access**. No app release
or restart is needed. To revoke a manual grant in SQL Editor:

```sql
update public.user_entitlements
set revoked_at = now(), updated_at = now()
where user_id = 'AUTH-USER-UUID' and entitlement = 'premium' and source = 'manual';
```

Expiry and revocation are enforced by the server on each paid Places request.
The client cannot grant itself Premium. Authenticated users can only read their
own entitlement rows. The email helper is executable only by the administrator,
not by authenticated users, anon, or the Edge Function's service-role RPC.

## Pilot allowances

Edit `public.places_plan_limits` in Table Editor to change these values. Reapplying
the migration preserves edited values and existing counters.

| Action | Demo, once per Auth account | Premium, per UTC calendar month |
| --- | ---: | ---: |
| Search | 5 | 20 |
| Place Details | 10 | 40 |
| Photo transfer | 10 | 40 |
| Website lookup | 5 | 10 |

The app displays the photo-transfer allowance as **photo previews**. Thumbnail metadata
arrives in Text Search, so visible thumbnails consume photo transfers without an
additional details request. Enlarging a loaded thumbnail consumes neither allowance.
Details remain available for saved-name restoration. Failed upstream calls still
consume reservations. Rejected requests
do not debit usage. The original two-second cooldown and daily pilot safety caps
still apply. The access endpoint includes availability today as well as the plan
balance; today's balance also includes the endpoint's shared daily capacity.

Premium grants do not imply unlimited use. Monthly and annual products can grant
the same entitlement; this pilot's quota renews by UTC calendar month, independent
of the grant's start date. Extending, revoking, or switching sources cannot reset a
current month's Premium usage. Expiry falls back to the original Demo balance.

Daily usage is retained under the existing 35-day policy. Lifetime Demo counters
remain until account deletion; older Premium month counters expire after 65 days.
Deleting an Auth account cascades both entitlements and usage. Access status checks
do not call Google or consume allowances.

## Google Play phase before accepting payments

1. Create a Google Play subscription, for example `travelset_premium`, with
   auto-renewing base plans `monthly` and `annual`. Decide prices and advertised
   allowances before activating sales. Both plans grant `premium`.
2. Integrate Play Billing in the Android app, display localized product prices
   obtained from Google, and require a signed-in Supabase account before purchase.
   Bind the purchase to an obfuscated Auth UUID; never use email as the purchase key.
3. Send purchase tokens to a trusted backend. Verify package, product, purchase
   state, account binding and expiry using Google Play Developer API before granting
   `source = google_play`. Store tokens in a private billing table with unique
   ownership; never grant access from a client flag or unverified notification.
4. Acknowledge completed purchases and process authenticated Real-time Developer
   Notifications, rechecking the Developer API. Handle renewals, cancellation,
   pending purchases, grace periods, account holds, expiry and refunds. Deduplicate
   notifications and protect against out-of-order updates.
5. Support restoring purchases and subscription management. Cancellation normally
   disables future renewal; access follows the verified paid-through expiry.
6. Test with Google Play license testers and internal releases. Being on an internal
   track alone does not make purchases free; use the designated test payment methods.
7. Before public sales, size shared project/Google quotas and budget reserves for
   the number of paying accounts. Today's small pilot safety caps are not a capacity
   promise for paid production. Consider separate free/paid capacity reservations.

Google Play setup, product IDs/prices, purchase verification and native checkout are
not configured by this pilot. The Premium screen therefore does not expose a fake
checkout or advertise ad removal/themes as already delivered.

References: [subscription base plans](https://support.google.com/googleplay/android-developer/answer/12154973),
[backend verification and notifications](https://developer.android.com/google/play/billing/backend),
[purchase integration](https://developer.android.com/google/play/billing/integrate),
[license testing](https://developer.android.com/google/play/billing/test).
