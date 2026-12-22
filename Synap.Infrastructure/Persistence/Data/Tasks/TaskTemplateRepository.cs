using Microsoft.EntityFrameworkCore;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Data.Tasks;

public sealed class TaskTemplateRepository : AbsWriteRepository<TaskTemplate, TaskTemplateId>, ITaskTemplateRepository
{
    private readonly SynapDbContext _context;

    public TaskTemplateRepository(SynapDbContext context) : base(context)
    {
        _context = context;
    }

    public Task<TaskTemplate?> GetOwnedAsync(Guid templateId, Guid userId, CancellationToken cancellationToken = default)
    {
        var id = TaskTemplateId.CreateFromDatabase(templateId);
        var owner = UserId.CreateFromDatabase(userId);
        return _context.Set<TaskTemplate>().AsTracking().FirstOrDefaultAsync(t => t.Id == id && t.UserId == owner, cancellationToken);
    }

    public async Task<IReadOnlyList<TaskTemplate>> ListByUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var owner = UserId.CreateFromDatabase(userId);
        return await _context.Set<TaskTemplate>().AsNoTracking().Where(t => t.UserId == owner).ToListAsync(cancellationToken);
    }

    public Task<int> CountAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var owner = UserId.CreateFromDatabase(userId);
        return _context.Set<TaskTemplate>().CountAsync(t => t.UserId == owner, cancellationToken);
    }
}
