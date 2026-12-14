import { PGlite } from '@electric-sql/pglite';
import { readFile } from 'node:fs/promises';
import assert from 'node:assert/strict';

const db = new PGlite(); let checks = 0;
const check = (value, message) => { assert.ok(value, message); console.log('PASS ' + message); checks++; };
const user = '11111111-1111-4111-8111-111111111111';
const other = '22222222-2222-4222-8222-222222222222';
await db.exec(`CREATE ROLE anon; CREATE ROLE authenticated; CREATE ROLE service_role;
 CREATE SCHEMA auth; GRANT USAGE ON SCHEMA auth TO authenticated;
 CREATE TABLE auth.users(id uuid PRIMARY KEY, email text UNIQUE);
 CREATE FUNCTION auth.uid() RETURNS uuid LANGUAGE sql STABLE AS $$ SELECT nullif(current_setting('request.jwt.claim.sub',true),'')::uuid $$;
 INSERT INTO auth.users VALUES('${user}','tester@example.test'),('${other}','other@example.test');`);
for (const migration of ['20261122_add_places_quota.sql','20261122_describe_places_limits.sql','20261124_add_premium_pilot.sql'])
  await db.exec(await readFile(new URL('../../../Database/Migrations/' + migration, import.meta.url), 'utf8'));
const access = async (id = user) => (await db.query('SELECT public.places_get_access($1) AS result',[id])).rows[0].result;
const reserve = async action => (await db.query('SELECT public.places_reserve_request($1,$2) AS result',[user,action])).rows[0].result;
const cooldown = async () => db.exec(`UPDATE packo_private.places_user_usage SET last_used_at=now()-interval '3 seconds'`);
let snapshot = await access();
check(snapshot.plan === 'demo' && snapshot.premiumUntil === null && snapshot.quotas.find(q=>q.action==='search').remaining === 3,
  'An account starts in Demo without needing an entitlement row');
await db.exec('SET ROLE service_role');
check((await access()).plan === 'demo', 'The verified server can read access without reserving a paid request');
await db.exec('RESET ROLE');
for(let i=0;i<3;i++){ await cooldown(); assert.equal((await reserve('search')).allowed,true); }
const dailyBefore = (await db.query('SELECT sum(used)::int AS n FROM packo_private.places_global_usage')).rows[0].n;
check((await reserve('search')).reason === 'plan_limit' && (await reserve('search')).plan === 'demo',
  'Demo stops at its lifetime search allowance before any Google request');
check((await db.query('SELECT sum(used)::int AS n FROM packo_private.places_global_usage')).rows[0].n === dailyBefore,
  'An exhausted plan does not debit the original pilot counters');
const freeSearchMigration = await readFile(new URL('../../../Database/Migrations/20261214_update_free_places_search_limit.sql', import.meta.url), 'utf8');
await db.exec(freeSearchMigration);
snapshot = await access();
check(snapshot.quotas.find(q=>q.action==='search').limit === 5
  && snapshot.quotas.find(q=>q.action==='search').used === 3
  && snapshot.quotas.find(q=>q.action==='search').remaining === 2,
  'The five-search migration preserves the three requests already used by an existing account');
for(let i=0;i<2;i++){ await cooldown(); assert.equal((await reserve('search')).allowed,true); }
check((await reserve('search')).reason === 'plan_limit'
  && (await access()).quotas.find(q=>q.action==='search').used === 5,
  'Free search access stops after five requests across the account');
check((await access(other)).quotas.find(q=>q.action==='search').remaining === 5,
  'Another free account receives its own five-search allowance');
await db.exec(`SELECT packo_private.grant_premium_by_email('TESTER@example.test',30)`);
snapshot = await access();
check(snapshot.plan === 'premium' && snapshot.source === 'manual' && snapshot.premiumUntil
  && snapshot.quotas.find(q=>q.action==='search').used === 0 && snapshot.periodEnd,
  'A manual email lookup grants expiring Premium to the canonical Auth UUID');
check(snapshot.quotas.find(q=>q.action==='search').todayRemaining === 5 && snapshot.dailyResetAt,
  'Displayed daily availability also respects existing account and shared pilot caps');
check((await access(other)).plan === 'demo', 'A grant cannot affect another account');
await cooldown();
assert.equal((await reserve('search')).allowed,true);
const premiumUsed = (await access()).quotas.find(q=>q.action==='search').used;
await db.exec(`SELECT packo_private.grant_premium_by_email('tester@example.test',365)`);
check((await access()).quotas.find(q=>q.action==='search').used === premiumUsed,
  'Extending or changing a grant does not reset the current monthly allowance');
await db.exec(`UPDATE public.places_plan_limits SET max_requests=1 WHERE plan='premium' AND action='search'`);
check((await reserve('search')).reason === 'plan_limit' && (await reserve('search')).plan === 'premium',
  'Premium also has a configurable monthly cap');
assert.equal((await db.query('SELECT public.places_consume_quota($1,$2) AS allowed',[user,'search'])).rows[0].allowed,false);
check(true, 'The legacy boolean reservation cannot bypass the new plan cap');
await db.exec(`UPDATE packo_private.places_plan_usage SET period_start=(period_start-interval '1 month')::date WHERE plan='premium'`);
check((await access()).quotas.find(q=>q.action==='search').remaining === 1,
  'Premium usage renews by UTC calendar month, including for a year-long grant');
await db.exec(`UPDATE public.user_entitlements SET valid_from=now()-interval '40 days',valid_until=now()-interval '1 second' WHERE user_id='${user}'`);
check((await access()).plan === 'demo' && (await reserve('search')).reason === 'plan_limit',
  'Expired Premium falls back to the original Demo balance without a new free allowance');
await db.exec(`SELECT packo_private.grant_premium_by_email('tester@example.test',30)`);
await db.exec(`UPDATE public.user_entitlements SET revoked_at=now() WHERE user_id='${user}'`);
check((await access()).plan === 'demo', 'Revoking a manual grant immediately removes Premium access');
for (const role of ['anon','authenticated']) {
  await db.exec(`SET ROLE ${role}`);
  await assert.rejects(()=>access());
  await assert.rejects(()=>reserve('search'));
  await assert.rejects(()=>db.exec(`SELECT packo_private.grant_premium_by_email('tester@example.test',30)`));
  await assert.rejects(()=>db.exec(`UPDATE public.user_entitlements SET valid_until=now()+interval '1 year'`));
  check(true, `${role} cannot grant Premium, modify allowances or invoke another account's privileged RPC`);
  await db.exec('RESET ROLE');
}
await db.exec(`SET request.jwt.claim.sub='${other}'; SET ROLE authenticated`);
check((await db.query('SELECT * FROM public.user_entitlements')).rows.length === 0,
  'RLS hides another account’s entitlement rows');
await db.exec('RESET ROLE');
await assert.rejects(()=>db.exec(`SELECT packo_private.grant_premium_by_email('missing@example.test',30)`));
await assert.rejects(()=>db.exec(`SELECT packo_private.grant_premium_by_email('tester@example.test',0)`));
check(true, 'Manual grants require an existing account and a positive expiry');
const beforeRedeploy = await access();
await db.exec(await readFile(new URL('../../../Database/Migrations/20261124_add_premium_pilot.sql', import.meta.url), 'utf8'));
await db.exec(freeSearchMigration);
const afterRedeploy = await access();
check(afterRedeploy.plan === beforeRedeploy.plan
  && JSON.stringify(afterRedeploy.quotas) === JSON.stringify(beforeRedeploy.quotas),
  'Redeployment preserves grants, configured limits and usage counters');
await db.exec(`DELETE FROM auth.users WHERE id='${user}'`);
check((await db.query('SELECT * FROM public.user_entitlements')).rows.length === 0
  && (await db.query('SELECT * FROM packo_private.places_plan_usage')).rows.length === 0,
  'Deleting an account also deletes its entitlements and plan counters');
await db.close();
console.log(`${checks} Premium checks passed.`);
