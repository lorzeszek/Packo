BEGIN;

-- Access belongs to an Auth UUID. Manual grants never masquerade as a payment.
CREATE TABLE IF NOT EXISTS public.user_entitlements (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id uuid NOT NULL REFERENCES auth.users(id) ON DELETE CASCADE,
    entitlement text NOT NULL DEFAULT 'premium' CHECK (entitlement = 'premium'),
    source text NOT NULL DEFAULT 'manual' CHECK (source IN ('manual', 'google_play')),
    valid_from timestamptz NOT NULL DEFAULT now(),
    valid_until timestamptz NOT NULL,
    revoked_at timestamptz,
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE(user_id, entitlement, source),
    CHECK (valid_until > valid_from)
);
ALTER TABLE public.user_entitlements ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON public.user_entitlements FROM PUBLIC, anon, authenticated;
GRANT SELECT ON public.user_entitlements TO authenticated;
GRANT ALL ON public.user_entitlements TO service_role;
DROP POLICY IF EXISTS entitlement_read_own ON public.user_entitlements;
CREATE POLICY entitlement_read_own ON public.user_entitlements FOR SELECT TO authenticated
    USING (user_id = (SELECT auth.uid()));

-- Pilot values are editable in the Dashboard, without shipping another APK.
CREATE TABLE IF NOT EXISTS public.places_plan_limits (
    plan text NOT NULL CHECK (plan IN ('demo', 'premium')),
    action text NOT NULL CHECK (action IN ('search', 'details', 'photo', 'website')),
    max_requests integer NOT NULL CHECK (max_requests BETWEEN 0 AND 100000),
    period text NOT NULL CHECK (period IN ('lifetime', 'month')),
    PRIMARY KEY(plan, action),
    CHECK (period = CASE WHEN plan = 'demo' THEN 'lifetime' ELSE 'month' END)
);
INSERT INTO public.places_plan_limits VALUES
    ('demo','search',3,'lifetime'), ('demo','details',10,'lifetime'),
    ('demo','photo',10,'lifetime'), ('demo','website',5,'lifetime'),
    ('premium','search',20,'month'), ('premium','details',40,'month'),
    ('premium','photo',40,'month'), ('premium','website',10,'month')
ON CONFLICT DO NOTHING;
ALTER TABLE public.places_plan_limits ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON public.places_plan_limits FROM PUBLIC, anon, authenticated;
GRANT ALL ON public.places_plan_limits TO service_role;

CREATE TABLE IF NOT EXISTS packo_private.places_plan_usage (
    user_id uuid NOT NULL REFERENCES auth.users(id) ON DELETE CASCADE,
    plan text NOT NULL,
    period_start date NOT NULL,
    action text NOT NULL,
    used integer NOT NULL DEFAULT 0 CHECK (used >= 0),
    PRIMARY KEY(user_id, plan, period_start, action),
    FOREIGN KEY(plan, action) REFERENCES public.places_plan_limits(plan, action)
);
ALTER TABLE packo_private.places_plan_usage ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON packo_private.places_plan_usage FROM PUBLIC, anon, authenticated;

CREATE OR REPLACE FUNCTION public.places_get_access(p_user_id uuid)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path = '' AS $$
DECLARE
    v_until timestamptz; v_source text; v_plan text; v_period date; v_end timestamptz; v_quotas jsonb;
BEGIN
    IF NOT EXISTS (SELECT 1 FROM auth.users WHERE id = p_user_id) THEN RETURN NULL; END IF;
    SELECT valid_until, source INTO v_until, v_source FROM public.user_entitlements
        WHERE user_id = p_user_id AND entitlement = 'premium' AND revoked_at IS NULL
            AND valid_from <= pg_catalog.now() AND valid_until > pg_catalog.now()
        ORDER BY valid_until DESC LIMIT 1;
    v_plan := CASE WHEN v_until IS NULL THEN 'demo' ELSE 'premium' END;
    v_period := CASE WHEN v_plan = 'demo' THEN date '1970-01-01'
        ELSE date_trunc('month', pg_catalog.now() AT TIME ZONE 'UTC')::date END;
    v_end := CASE WHEN v_plan = 'premium'
        THEN (v_period::timestamp + interval '1 month') AT TIME ZONE 'UTC' ELSE NULL END;
    SELECT jsonb_agg(jsonb_build_object('action', l.action, 'limit', l.max_requests,
        'used', coalesce(u.used, 0), 'remaining', greatest(0, l.max_requests - coalesce(u.used, 0)),
        'todayRemaining', greatest(0, least(l.max_requests - coalesce(u.used, 0),
            (CASE l.action WHEN 'details' THEN 20 ELSE 10 END) - coalesce(d.used, 0),
            (CASE WHEN l.action IN ('search','details') THEN 100 ELSE 20 END) - coalesce(g.used, 0))))
        ORDER BY CASE l.action WHEN 'search' THEN 1 WHEN 'details' THEN 2 WHEN 'photo' THEN 3 ELSE 4 END)
    INTO v_quotas FROM public.places_plan_limits l
        LEFT JOIN packo_private.places_plan_usage u ON u.user_id = p_user_id AND u.plan = l.plan
            AND u.action = l.action AND u.period_start = v_period
        LEFT JOIN packo_private.places_user_usage d ON d.user_id = p_user_id AND d.action = l.action
            AND d.usage_day = (pg_catalog.now() AT TIME ZONE 'UTC')::date
        LEFT JOIN packo_private.places_global_usage g ON g.action = l.action
            AND g.usage_day = (pg_catalog.now() AT TIME ZONE 'UTC')::date
        WHERE l.plan = v_plan;
    RETURN jsonb_build_object('plan', v_plan, 'premiumUntil', v_until, 'source', v_source,
        'periodEnd', v_end, 'quotas', v_quotas, 'serverTime', pg_catalog.now(),
        'dailyResetAt', (((pg_catalog.now() AT TIME ZONE 'UTC')::date + 1)::timestamp AT TIME ZONE 'UTC'));
END;
$$;
REVOKE ALL ON FUNCTION public.places_get_access(uuid) FROM PUBLIC, anon, authenticated;
GRANT EXECUTE ON FUNCTION public.places_get_access(uuid) TO service_role;

-- Preserve the original pilot safety caps and their counters across rollout.
DO $$ BEGIN
    IF to_regprocedure('public.places_reserve_pilot_request(uuid,text)') IS NULL THEN
        ALTER FUNCTION public.places_reserve_request(uuid, text) RENAME TO places_reserve_pilot_request;
    END IF;
END $$;
REVOKE ALL ON FUNCTION public.places_reserve_pilot_request(uuid, text) FROM PUBLIC, anon, authenticated, service_role;

CREATE OR REPLACE FUNCTION public.places_reserve_request(p_user_id uuid, p_action text)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path = '' AS $$
DECLARE
    v_access jsonb; v_plan text; v_limit integer; v_used integer; v_period date; v_pilot jsonb;
BEGIN
    -- Serialize both the plan and daily reservations for this account.
    PERFORM 1 FROM auth.users WHERE id = p_user_id FOR UPDATE;
    IF NOT FOUND THEN RETURN jsonb_build_object('allowed', false, 'reason', 'invalid_user'); END IF;
    v_access := public.places_get_access(p_user_id);
    v_plan := v_access->>'plan';
    SELECT (q->>'limit')::integer, (q->>'used')::integer INTO v_limit, v_used
        FROM jsonb_array_elements(v_access->'quotas') q WHERE q->>'action' = p_action;
    IF v_limit IS NULL THEN RETURN jsonb_build_object('allowed', false, 'reason', 'invalid_action'); END IF;
    IF v_used >= v_limit THEN
        RETURN jsonb_build_object('allowed', false, 'reason', 'plan_limit', 'plan', v_plan,
            'limit', v_limit, 'used', v_used, 'periodEnd', v_access->'periodEnd');
    END IF;
    v_pilot := public.places_reserve_pilot_request(p_user_id, p_action);
    IF v_pilot->>'allowed' IS DISTINCT FROM 'true' THEN RETURN v_pilot; END IF;
    v_period := CASE WHEN v_plan = 'demo' THEN date '1970-01-01'
        ELSE date_trunc('month', pg_catalog.now() AT TIME ZONE 'UTC')::date END;
    INSERT INTO packo_private.places_plan_usage(user_id, plan, period_start, action, used)
        VALUES(p_user_id, v_plan, v_period, p_action, 1)
        ON CONFLICT (user_id, plan, period_start, action) DO UPDATE SET used = places_plan_usage.used + 1;
    DELETE FROM packo_private.places_plan_usage
        WHERE plan = 'premium' AND period_start < (pg_catalog.now() AT TIME ZONE 'UTC')::date - 65;
    RETURN jsonb_build_object('allowed', true, 'plan', v_plan, 'remaining', v_limit - v_used - 1);
END;
$$;
REVOKE ALL ON FUNCTION public.places_reserve_request(uuid, text) FROM PUBLIC, anon, authenticated;
GRANT EXECUTE ON FUNCTION public.places_reserve_request(uuid, text) TO service_role;

CREATE OR REPLACE FUNCTION public.places_consume_quota(p_user_id uuid, p_action text)
RETURNS boolean LANGUAGE sql SECURITY DEFINER SET search_path = '' AS $$
    SELECT coalesce((public.places_reserve_request(p_user_id, p_action)->>'allowed')::boolean, false)
$$;
REVOKE ALL ON FUNCTION public.places_consume_quota(uuid, text) FROM PUBLIC, anon, authenticated;
GRANT EXECUTE ON FUNCTION public.places_consume_quota(uuid, text) TO service_role;

-- SQL Editor / administrator only. Neither the app nor service-role RPC can self-grant.
CREATE OR REPLACE FUNCTION packo_private.grant_premium_by_email(p_email text, p_days integer DEFAULT 30)
RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER SET search_path = '' AS $$
DECLARE v_user uuid;
BEGIN
    IF p_days < 1 OR p_days > 3660 OR p_days IS NULL THEN RAISE EXCEPTION 'Choose between 1 and 3660 days'; END IF;
    SELECT id INTO STRICT v_user FROM auth.users WHERE lower(email) = lower(trim(p_email));
    INSERT INTO public.user_entitlements(user_id, source, valid_from, valid_until, revoked_at)
        VALUES(v_user, 'manual', pg_catalog.now(), pg_catalog.now() + p_days * interval '1 day', NULL)
        ON CONFLICT(user_id, entitlement, source) DO UPDATE
            SET valid_from = EXCLUDED.valid_from, valid_until = EXCLUDED.valid_until,
                revoked_at = NULL, updated_at = pg_catalog.now();
    RETURN v_user;
END;
$$;
REVOKE ALL ON FUNCTION packo_private.grant_premium_by_email(text, integer) FROM PUBLIC, anon, authenticated, service_role;
GRANT EXECUTE ON FUNCTION packo_private.grant_premium_by_email(text, integer) TO postgres;

NOTIFY pgrst, 'reload schema';
COMMIT;
