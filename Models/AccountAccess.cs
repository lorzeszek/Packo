namespace Packo.Models;

public sealed record AccountAccess(string Plan, DateTimeOffset? PremiumUntil, string? Source,
    DateTimeOffset? PeriodEnd, IReadOnlyList<AccessQuota> Quotas, DateTimeOffset ServerTime, DateTimeOffset? DailyResetAt = null);

public sealed record AccessQuota(string Action, int Limit, int Used, int Remaining, int? TodayRemaining = null);
