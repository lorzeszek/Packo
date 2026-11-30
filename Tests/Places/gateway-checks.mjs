import assert from 'node:assert/strict';
import { createHandler } from '../../supabase/functions/trip-places/handler.mjs';

let checks = 0;
const check = (value, message) => { assert.ok(value, message); console.log('PASS ' + message); checks++; };
const config = { supabaseUrl: 'https://project.supabase.co', anonKey: 'public-key', serviceKey: 'service-key', googleKey: 'google-secret' };
const userId = '11111111-1111-4111-8111-111111111111';
const requests = [];
let authorized = true, quotaReady = true, googleStatus = 200, bulkCount = 0, photoCount = 1;
let reservation = { allowed: true };
const fetcher = async (url, options = {}) => {
  requests.push({ url, ...options });
  if (url.endsWith('/auth/v1/user')) return Response.json({ id: userId }, { status: authorized ? 200 : 401 });
  if (url.endsWith('/rpc/places_reserve_request')) return Response.json(reservation, { status: quotaReady ? 200 : 404 });
  if (url.endsWith('/rpc/places_get_access')) return Response.json({ plan:'demo', quotas:[] });
  if (url.startsWith('https://places.googleapis.com/') && googleStatus !== 200) return Response.json({}, { status: googleStatus });
  if (url.startsWith('https://cdn.googleusercontent.com/')) return new Response(new Uint8Array([1,2,3]), { headers: { 'content-type': 'image/jpeg' } });
  if (url.includes('/media?')) return Response.json({ photoUri: 'https://cdn.googleusercontent.com/photo' });
  if (options.headers?.['X-Goog-FieldMask'] === 'websiteUri') return Response.json({ websiteUri: 'https://museum.example' });
  const place = { id: 'ChIJMuseum', displayName: { text: 'Museum' }, formattedAddress: 'Address', location: { latitude: 52, longitude: 21 },
    attributions: [{ provider: 'Provider', providerUri: 'https://provider.example' }],
    photos: Array.from({length:photoCount},(_,i)=>({ name: 'places/ChIJMuseum/photos/' + (i ? 'reference' + i : 'reference'),
      authorAttributions: [{ displayName: 'Author' + i, uri: 'https://author.example/' + i }],
      googleMapsUri: 'https://maps.google.com/photo/' + i })) };
  return Response.json(url.endsWith('places:searchText')
    ? { places: bulkCount ? Array.from({length:bulkCount},(_,i)=>({...place,id:'ChIJMuseum'+i})) : [place, place] } : place);
};
const handler = createHandler(config, fetcher);
const post = (body, auth = true) => handler(new Request('https://project.supabase.co/functions/v1/trip-places', {
  method: 'POST', headers: { 'content-type': 'application/json', ...(auth ? { authorization: 'Bearer test-user-access-token' } : {}) }, body: JSON.stringify(body),
}));

check((await post({ action: 'search', destination: 'Warszawa' }, false)).status === 401 && requests.length === 0,
  'An unauthenticated caller cannot reach Auth, quota or the paid API');
authorized = false;
check((await post({ action: 'search', destination: 'Warszawa' })).status === 401 && requests.length === 1,
  'An invalid bearer token cannot reach quota or Google');
authorized = true; requests.length = 0;
const access = await post({ action: 'access', userId: 'somebody-else', plan: 'premium' });
check(access.ok && (await access.json()).plan === 'demo' && requests.length === 2
  && JSON.parse(requests[1].body).p_user_id === userId && requests[1].url.endsWith('/rpc/places_get_access'),
  'Access checks use the verified account and never debit quota or call Google');
requests.length = 0;
check((await post({ action: 'website', placeId: 'google:../../secret' })).status === 400 && requests.length === 1,
  'Untrusted IDs cannot modify the upstream URL or trigger paid requests');
requests.length = 0; quotaReady = false;
check((await post({ action: 'search', destination: 'Warszawa' })).status === 503 && requests.length === 2,
  'A missing quota migration fails closed before paid requests');
quotaReady = true;
for (const plan of ['demo','premium']) {
  reservation = { allowed:false, reason:'plan_limit', plan, limit:3, used:3 };
  requests.length = 0;
  const denied = await post({ action:'search',destination:'Warszawa',plan:'premium' });
  check(denied.status === 429 && (await denied.json()).code === (plan === 'demo' ? 'demo_exhausted' : 'premium_limit')
    && requests.length === 2, `${plan} plan caps block paid calls even when the client claims Premium`);
}
reservation = { allowed: false, reason: 'daily_limit', scope: 'account', limit: 10, used: 10, retryAfter: 1200 };
requests.length = 0;
const searchLimit = await post({ action: 'search', destination: 'Warszawa' });
const searchLimitBody = await searchLimit.json();
check(searchLimit.status === 429 && searchLimitBody.code === 'search_daily_limit'
  && searchLimitBody.scope === 'account' && searchLimitBody.used === 10
  && searchLimit.headers.get('retry-after') === '1200' && requests.length === 2,
  'A daily account search cap returns its specific reason without paid requests');
reservation = { allowed: false, reason: 'daily_limit', scope: 'project', limit: 20, used: 20, retryAfter: 1200 };
requests.length = 0;
const photoLimit = await post({ action: 'photo', photoReference: 'places/ChIJMuseum/photos/reference' });
const photoLimitBody = await photoLimit.json();
check(photoLimit.status === 429 && photoLimitBody.code === 'photo_daily_limit'
  && photoLimitBody.scope === 'project' && photoLimitBody.limit === 20 && requests.length === 2,
  'A shared photo cap is distinguishable from exhausted search quota');
reservation = { allowed: false, reason: 'cooldown', retryAfter: 2 };
requests.length = 0;
const cooldown = await post({ action: 'search', destination: 'Warszawa' });
check(cooldown.status === 429 && (await cooldown.json()).code === 'request_too_soon'
  && cooldown.headers.get('retry-after') === '2' && requests.length === 2,
  'A quick duplicate click reports a short cooldown instead of a daily cap');
reservation = { allowed: false, reason: 'invalid_user' };
requests.length = 0;
check((await post({ action: 'search', destination: 'Warszawa' })).status === 503 && requests.length === 2,
  'An unexpected reservation rejection still fails closed');
reservation = { allowed: true }; googleStatus = 429;
const upstreamLimit = await post({ action: 'search', destination: 'Warszawa' });
check(upstreamLimit.status === 429 && (await upstreamLimit.json()).code === 'google_rate_limited',
  'Google upstream throttling is distinct from application limits');
googleStatus = 200; requests.length = 0;
const summaryResponse = await post({ action:'summary', placeId:'google:ChIJMuseum', language:'pl' });
const summary = await summaryResponse.json();
check(summaryResponse.ok && summary.place.id === 'google:ChIJMuseum' && summary.place.name === 'Museum'
  && JSON.parse(requests[1].body).p_action === 'details'
  && requests[2].headers['X-Goog-FieldMask'] === 'id,displayName,attributions' && requests.length === 3
  && !('photos' in summary) && !('photoReference' in summary),
  'Saved-name restoration requests only Pro name fields by ID and debits the existing details allowance');
reservation = { allowed:false, reason:'daily_limit', scope:'account', limit:20, used:20 };
requests.length = 0;
const summaryLimit = await post({ action:'summary', placeId:'google:ChIJMuseum' });
check(summaryLimit.status === 429 && (await summaryLimit.json()).code === 'details_daily_limit'
  && requests.length === 2, 'Saved-name restoration respects the details daily cap before reaching Google');
reservation = { allowed:true }; requests.length = 0;
const response = await post({ action: 'search', destination: 'Warszawa', language: 'pl' });
const result = await response.json();
check(response.ok && result.places.length === 1 && result.places[0].id === 'google:ChIJMuseum',
  'Search normalizes and deduplicates real Google results');
check(response.headers.get('cache-control') === 'no-store' && !JSON.stringify(result).includes('google-secret'),
  'Responses disable storage caching and never expose the Google API key');
const search = requests.at(-1);
check(!search.headers['X-Goog-FieldMask'].includes('websiteUri') && !search.headers['X-Goog-FieldMask'].includes('rating')
  && search.headers['X-Goog-FieldMask'].includes('places.photos') && JSON.parse(search.body).pageSize === 20,
  'Discovery includes Pro photo metadata without downloading images or requesting Enterprise fields');
check(result.places[0].thumbnail.reference === 'places/ChIJMuseum/photos/reference'
  && result.places[0].thumbnail.attributions[0].name === 'Author0'
  && result.places[0].thumbnail.sourceUrl === 'https://maps.google.com/photo/0'
  && requests.length === 3,
  'The first thumbnail reference and its credits arrive with search, without extra details or media calls');
const quota = requests.find(x => x.url.includes('/rpc/'));
check(JSON.parse(quota.body).p_user_id === userId, 'Quota uses the verified Auth identity, never a body-supplied user ID');
requests.length = 0;
const details = await (await post({ action: 'details', placeId: 'google:ChIJMuseum', language: 'pl' })).json();
check(details.photoReference === 'places/ChIJMuseum/photos/reference' && details.photoAttributions[0].name === 'Author0'
  && requests.length === 3, 'Opening details returns a transient photo reference and required attribution');
photoCount = 3; requests.length = 0;
const pair = await (await post({ action:'details', placeId:'google:ChIJMuseum' })).json();
check(pair.photos.length === 2 && pair.photos[0].reference === pair.photoReference
  && pair.photos[0].attributions[0].name === 'Author0' && pair.photos[1].attributions[0].name === 'Author1'
  && requests.length === 3, 'One details request returns up to two distinct photo references with their own author credits');
requests.length = 0;
const photo = await post({ action: 'photo', photoReference: details.photoReference });
check(photo.headers.get('content-type') === 'image/jpeg' && (await photo.arrayBuffer()).byteLength === 3
  && !requests.at(-1).headers, 'Photo bytes are proxied without sending the API key to the CDN');
requests.length = 0;
check((await (await post({ action: 'website', placeId: 'google:ChIJMuseum' })).json()).websiteUrl === 'https://museum.example/'
  && requests.at(-1).headers['X-Goog-FieldMask'] === 'websiteUri', 'Only clicking website requests the Enterprise website field');
requests.length = 0;
check((await (await post({ action: 'search', destination: 'Warszawa', excludedIds: ['google:ChIJMuseum'] })).json()).places.length === 0,
  'Saved place identifiers are excluded from suggestions');
requests.length = 0;
check((await post({ action: 'photo', photoReference: 'https://attacker.example/private' })).status === 400,
  'Photo references cannot become arbitrary server-side URLs');
bulkCount = 25; requests.length = 0;
const batch = await (await post({ action:'search', destination:'Warszawa' })).json();
check(batch.places.length === 20 && requests.length === 3, 'A single paid request provides up to twenty unique suggestions');
console.log(`${checks} gateway checks passed.`);
