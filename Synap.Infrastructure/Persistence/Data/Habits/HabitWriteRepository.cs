using Microsoft.EntityFrameworkCore;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Data.Habits;

public sealed class HabitWriteRepository : AbsWriteRepository<Habit, HabitId>, IHabitWriteRepository
{
    private readonly SynapDbContext _context;

    public HabitWriteRepository(SynapDbContext context) : base(context)
    {
        _context = context;
    }

    public Task<Habit?> GetOwnedByUserAsync(Guid habitId, Guid userId, CancellationToken cancellationToken = default)
    {
        var id = HabitId.CreateFromDatabase(habitId);
        var owner = UserId.CreateFromDatabase(userId);
        return _context.Set<Habit>().AsTracking().FirstOrDefaultAsync(h => h.Id == id && h.UserId == owner, cancellationToken);
    }

    // ponytail: carga el historial entero de cada hábito para la mejor racha (habitos design.md D2).
    public async Task<IReadOnlyList<Habit>> ListByUserAsync(Guid userId, bool archived, CancellationToken cancellationToken = default)
    {
        var owner = UserId.CreateFromDatabase(userId);
        return await _context.Set<Habit>()
            .AsNoTracking()
            .Where(h => h.UserId == owner && (h.ArchivedAt != null) == archived)
            .OrderBy(h => h.FechaCreacion)
            .ToListAsync(cancellationToken);
    }

    public Task<int> CountActiveAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var owner = UserId.CreateFromDatabase(userId);
        return _context.Set<Habit>().CountAsync(h => h.UserId == owner && h.ArchivedAt == null, cancellationToken);
    }
}
