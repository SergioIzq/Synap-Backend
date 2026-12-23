using Microsoft.EntityFrameworkCore;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Data.Goals;

public sealed class GoalRepository : AbsWriteRepository<Goal, GoalId>, IGoalRepository
{
    public GoalRepository(SynapDbContext context) : base(context)
    {
    }

    public Task<Goal?> GetOwnedAsync(Guid goalId, Guid userId, CancellationToken cancellationToken = default)
    {
        var id = GoalId.CreateFromDatabase(goalId);
        var owner = UserId.CreateFromDatabase(userId);

        // Como las tareas: la propiedad se comprueba en la consulta, a través del elemento.
        return Context.Set<Goal>()
            .AsTracking()
            .Where(g => g.Id == id && Context.Set<Area>().Any(a => a.Id == g.AreaId && a.UserId == owner))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Goal>> ListByAreaAsync(Guid areaId, CancellationToken cancellationToken = default)
    {
        var area = AreaId.CreateFromDatabase(areaId);
        return await Context.Set<Goal>().AsNoTracking().Where(g => g.AreaId == area).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Goal>> ListKashLinkedAsync(Guid areaId, CancellationToken cancellationToken = default)
        => await KashLinkedQuery(areaId).ToListAsync(cancellationToken);

    internal IQueryable<Goal> KashLinkedQuery(Guid areaId)
    {
        var area = AreaId.CreateFromDatabase(areaId);
        return Context.Set<Goal>().AsTracking().Where(g => g.AreaId == area && g.KashGoalId != null && g.AchievedAt == null);
    }

    public Task<int> CountByAreaAsync(Guid areaId, CancellationToken cancellationToken = default)
    {
        var area = AreaId.CreateFromDatabase(areaId);
        return Context.Set<Goal>().CountAsync(g => g.AreaId == area, cancellationToken);
    }

    public async Task<IReadOnlyList<GoalTaskInfo>> OwnedTasksAsync(
        Guid userId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default)
    {
        if (taskIds.Count == 0)
        {
            return [];
        }

        var rows = await OwnedTasksQuery(userId, taskIds).ToListAsync(cancellationToken);
        return rows.Select(r => new GoalTaskInfo(r.Id.Value, r.Title, r.Status, r.AreaId.Value, r.AreaName)).ToList();
    }

    internal IQueryable<OwnedTaskRow> OwnedTasksQuery(Guid userId, IReadOnlyCollection<Guid> taskIds)
    {
        var owner = UserId.CreateFromDatabase(userId);
        var ids = taskIds.Select(WorkTaskId.CreateFromDatabase).ToList();
        return Context.Set<WorkTask>()
            .AsNoTracking()
            .Where(t => ids.Contains(t.Id))
            .Join(
                Context.Set<Area>().Where(a => a.UserId == owner),
                t => t.AreaId,
                a => a.Id,
                (t, a) => new OwnedTaskRow { Id = t.Id, Title = t.Title, Status = t.Status, AreaId = a.Id, AreaName = a.Name });
    }

    internal sealed class OwnedTaskRow
    {
        public WorkTaskId Id { get; init; }
        public string Title { get; init; } = string.Empty;
        public WorkTaskStatus Status { get; init; }
        public AreaId AreaId { get; init; }
        public string AreaName { get; init; } = string.Empty;
    }
}
