using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Domain;

public interface IGoalRepository : IWriteRepository<Goal, GoalId>
{
    /// <summary>Tracked, con sus tareas vinculadas; null si no existe o su elemento es de otro usuario.</summary>
    Task<Goal?> GetOwnedAsync(Guid goalId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Sin seguimiento, con sus tareas vinculadas y sin orden. Quien llama comprueba que el elemento es del usuario.</summary>
    Task<IReadOnlyList<Goal>> ListByAreaAsync(Guid areaId, CancellationToken cancellationToken = default);

    /// <summary>Tracked: los vinculados a Kash y sin conseguir. Quien llama comprueba que el elemento es del usuario.</summary>
    Task<IReadOnlyList<Goal>> ListKashLinkedAsync(Guid areaId, CancellationToken cancellationToken = default);

    Task<int> CountByAreaAsync(Guid areaId, CancellationToken cancellationToken = default);

    /// <summary>De las tareas indicadas, las que son del usuario; las ajenas o inexistentes no aparecen.</summary>
    Task<IReadOnlyList<GoalTaskInfo>> OwnedTasksAsync(Guid userId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default);
}

/// <summary>Lo que un objetivo necesita saber de una tarea vinculada.</summary>
public sealed record GoalTaskInfo(Guid Id, string Title, WorkTaskStatus Status, Guid AreaId, string AreaName);
