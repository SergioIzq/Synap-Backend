using Microsoft.EntityFrameworkCore;
using Synap.Domain.Capture;
using Synap.Infrastructure.Persistence.Command;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Data.Capture;

public sealed class TelegramCaptureRepository : ITelegramCaptureRepository
{
    private readonly SynapDbContext _context;

    public TelegramCaptureRepository(SynapDbContext context)
    {
        _context = context;
    }

    public Task<bool> ExistsAsync(string chatId, long updateMessageId, CancellationToken cancellationToken = default)
        => _context.Set<TelegramCapture>().AnyAsync(c => c.ChatId == chatId && c.UpdateMessageId == updateMessageId, cancellationToken);

    public async Task AddAsync(TelegramCapture capture, CancellationToken cancellationToken = default)
        => await _context.Set<TelegramCapture>().AddAsync(capture, cancellationToken);

    public Task<TelegramCapture?> GetOwnedAsync(long id, Guid userId, CancellationToken cancellationToken = default)
    {
        var owner = UserId.CreateFromDatabase(userId);
        return _context.Set<TelegramCapture>().AsTracking().FirstOrDefaultAsync(c => c.Id == id && c.UserId == owner, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, DateTime>> LastActivityByAreaAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var rows = await _context.Database.SqlQuery<AreaActivity>($"""
            SELECT x.area_id AS "AreaId", MAX(x.updated_at) AS "LastActivity"
            FROM (
                SELECT t.area_id, t.updated_at FROM tasks t JOIN areas a ON a.id = t.area_id WHERE a.user_id = {userId}
                UNION ALL
                SELECT n.area_id, n.updated_at FROM notes n WHERE n.user_id = {userId} AND n.area_id IS NOT NULL
            ) x
            GROUP BY x.area_id
            """).ToListAsync(cancellationToken);

        return rows.ToDictionary(r => r.AreaId, r => r.LastActivity);
    }

    private sealed record AreaActivity(Guid AreaId, DateTime LastActivity);
}
