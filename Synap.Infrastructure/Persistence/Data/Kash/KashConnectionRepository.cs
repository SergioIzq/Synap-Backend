using Microsoft.EntityFrameworkCore;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Data.Kash;

public sealed class KashConnectionRepository : AbsWriteRepository<KashConnection, UserId>, IKashConnectionRepository
{
    public KashConnectionRepository(SynapDbContext context) : base(context)
    {
    }

    public Task<KashConnection?> FindAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var id = UserId.CreateFromDatabase(userId);
        return Context.Set<KashConnection>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
    }

    public Task SetNeedsReconnectAsync(
        Guid userId, string tokenEncrypted, DateTime? sinceUtc, CancellationToken cancellationToken = default)
    {
        var id = UserId.CreateFromDatabase(userId);
        return Context.Set<KashConnection>()
            .Where(c => c.Id == id && c.TokenEncrypted == tokenEncrypted)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.NeedsReconnectSince, sinceUtc), cancellationToken);
    }
}
