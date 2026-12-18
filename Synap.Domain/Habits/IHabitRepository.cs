using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Domain;

public interface IHabitWriteRepository : IWriteRepository<Habit, HabitId>
{
    /// <summary>Tracked, con sus días marcados; null si no existe o es de otro usuario.</summary>
    Task<Habit?> GetOwnedByUserAsync(Guid habitId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Sin seguimiento, con sus días marcados, en el orden en que se crearon.</summary>
    Task<IReadOnlyList<Habit>> ListByUserAsync(Guid userId, bool archived, CancellationToken cancellationToken = default);

    Task<int> CountActiveAsync(Guid userId, CancellationToken cancellationToken = default);
}
