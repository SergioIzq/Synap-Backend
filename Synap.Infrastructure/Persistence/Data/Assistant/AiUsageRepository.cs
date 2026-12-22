using Microsoft.EntityFrameworkCore;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Data.Assistant;

public sealed class AiUsageRepository(SynapDbContext context) : IAiUsageRepository
{
    public Task AddAsync(Guid userId, DateOnly day, string model, AiUsageDelta delta, CancellationToken cancellationToken = default)
    {
        var limit = delta.Limit;

        // De dos preguntas simultáneas se queda el límite visto más tarde, no el que se guarda el último.
        return context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO ai_usage AS u (user_id, day, model, requests, input_tokens, cached_tokens, output_tokens,
                                       limit_total, limit_remaining, limit_seen_at, limit_resets_at)
            VALUES ({userId}, {day}, {model}, {delta.Requests}, {delta.InputTokens}, {delta.CachedTokens}, {delta.OutputTokens},
                    {limit?.Total}::integer, {limit?.Remaining}::integer, {limit?.SeenAt}::timestamp, {limit?.ResetsAt}::timestamp)
            ON CONFLICT (user_id, day, model) DO UPDATE
            SET requests = u.requests + EXCLUDED.requests,
                input_tokens = u.input_tokens + EXCLUDED.input_tokens,
                cached_tokens = u.cached_tokens + EXCLUDED.cached_tokens,
                output_tokens = u.output_tokens + EXCLUDED.output_tokens,
                (limit_total, limit_remaining, limit_seen_at, limit_resets_at) = (
                    SELECT * FROM (VALUES
                        (EXCLUDED.limit_total, EXCLUDED.limit_remaining, EXCLUDED.limit_seen_at, EXCLUDED.limit_resets_at),
                        (u.limit_total, u.limit_remaining, u.limit_seen_at, u.limit_resets_at)) AS l (total, remaining, seen_at, resets_at)
                    ORDER BY l.seen_at DESC NULLS LAST
                    LIMIT 1)
            """,
            cancellationToken);
    }

    public async Task<IReadOnlyList<AiModelUsage>> ListAsync(
        Guid userId, DateOnly day, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var owner = UserId.CreateFromDatabase(userId);
        var rows = await context.Set<AiUsage>().AsNoTracking()
            .Where(u => u.UserId == owner && (u.Day == day || u.LimitResetsAt > nowUtc))
            .ToListAsync(cancellationToken);

        return
        [
            .. rows.GroupBy(u => u.Model)
                .Select(model =>
                {
                    var today = model.FirstOrDefault(u => u.Day == day);
                    var seen = model.Where(u => u.LimitResetsAt > nowUtc).MaxBy(u => u.LimitSeenAt);
                    return new AiModelUsage(
                        model.Key, today?.Requests ?? 0, today?.InputTokens ?? 0, today?.CachedTokens ?? 0, today?.OutputTokens ?? 0,
                        seen is null ? null : new LlmDailyLimit(
                            seen.LimitTotal!.Value, seen.LimitRemaining!.Value, Utc(seen.LimitSeenAt!.Value), Utc(seen.LimitResetsAt!.Value)));
                })
                .OrderByDescending(m => m.Requests).ThenBy(m => m.Model, StringComparer.Ordinal),
        ];
    }

    // Las columnas no guardan la zona: sin esto la API enviaría la hora sin «Z» y la web la leería como local.
    private static DateTime Utc(DateTime stored) => DateTime.SpecifyKind(stored, DateTimeKind.Utc);

    public Task ClearLimitsAsync(Guid userId, CancellationToken cancellationToken = default)
        => context.Database.ExecuteSqlAsync(
            $"""
            UPDATE ai_usage
            SET limit_total = NULL, limit_remaining = NULL, limit_seen_at = NULL, limit_resets_at = NULL
            WHERE user_id = {userId} AND limit_seen_at IS NOT NULL
            """,
            cancellationToken);
}
