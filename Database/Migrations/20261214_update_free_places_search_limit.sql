-- Keep the existing per-account lifetime counter, including searches already used.
-- Raising the allowance does not reset usage or affect any Premium allowances.
UPDATE public.places_plan_limits
SET max_requests = 5
WHERE plan = 'demo' AND action = 'search';
