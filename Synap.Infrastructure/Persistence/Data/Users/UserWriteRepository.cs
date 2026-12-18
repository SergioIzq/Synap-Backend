using Microsoft.EntityFrameworkCore;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Data.Users;

public sealed class UserWriteRepository : AbsWriteRepository<User, UserId>, IUserWriteRepository
{
    public UserWriteRepository(SynapDbContext context) : base(context)
    {
    }

    public async Task<IReadOnlyList<User>> ListBriefingCandidatesAsync(
        DateOnly maxLocalDate, int limit, CancellationToken cancellationToken = default)
    {
        // The filtered index IX_users_briefing_enabled covers this, so on a deployment where
        // nobody has turned the briefing on it is no work at all.
        return await Context.Set<User>()
            .AsTracking()
            .Where(u => u.BriefingEnabled
                     && (u.BriefingLastResolvedOn == null || u.BriefingLastResolvedOn < maxLocalDate))
            .OrderBy(u => u.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<User>> ListWeeklyReviewReminderCandidatesAsync(int limit, CancellationToken cancellationToken = default)
    {
        // Cubierto por el índice filtrado de weekly_review_reminder_enabled.
        return await Context.Set<User>()
            .AsTracking()
            .Where(u => u.WeeklyReviewReminderEnabled)
            .OrderBy(u => u.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public async Task DeleteWithAllDataAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        // Raw SQL in a transaction: note_tags and note_embeddings go with their notes (ON DELETE
        // CASCADE); notes and tags only carry user_id, so they are deleted explicitly.
        // EnableRetryOnFailure requires user transactions to run through the execution strategy.
        var strategy = Context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await Context.Database.BeginTransactionAsync(cancellationToken);

            await Context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM notes WHERE user_id = {userId}", cancellationToken);
            await Context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM tags WHERE user_id = {userId}", cancellationToken);

            // Tareas antes que elementos: tasks.area_id es RESTRICT. Los ítems de checklist se van
            // con su tarea (CASCADE) y los elementos en un solo DELETE, que su FK al padre (NO
            // ACTION) permite (ambitos-y-tareas, specs/ambitos «Usuario borrado»).
            await Context.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM tasks WHERE area_id IN (SELECT id FROM areas WHERE user_id = {userId})", cancellationToken);
            await Context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM areas WHERE user_id = {userId}", cancellationToken);
            await Context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE id = {userId}", cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        });

        // Anything this context was tracking for the user is gone now.
        Context.ChangeTracker.Clear();
    }
}
