using Microsoft.EntityFrameworkCore;
using Synap.Application.Features.Calendar;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Data.Calendar;

/// <summary>Los bloques son filas de la copia reconocidas por su `UID` (bloques-de-tiempo design.md D1).</summary>
public sealed class TimeBlockRepository : ITimeBlockRepository
{
    private readonly SynapDbContext _context;

    public TimeBlockRepository(SynapDbContext context)
    {
        _context = context;
    }

    internal IQueryable<CalendarEventResource> ByTaskQuery(Guid userId, Guid taskId)
    {
        var prefix = $"{TimeBlock.UidPrefix}{taskId:D}-";
        return Active(userId).AsNoTracking().Where(e => e.Uid.ToLower().StartsWith(prefix)).OrderBy(e => e.StartsAtUtc);
    }

    public async Task<IReadOnlyList<CalendarEventResource>> ListByTaskAsync(
        Guid userId, Guid taskId, CancellationToken cancellationToken = default)
        => [.. (await ByTaskQuery(userId, taskId).ToListAsync(cancellationToken)).Where(e => TimeBlock.TaskOf(e.Uid) == taskId)];

    public async Task<CalendarEventResource?> GetBlockAsync(Guid userId, Guid eventId, CancellationToken cancellationToken = default)
    {
        var id = CalendarEventId.CreateFromDatabase(eventId);
        var resource = await Active(userId).AsTracking().FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

        return TimeBlock.TaskOf(resource?.Uid) is { } taskId
            && (await OwnedTasksDoneAsync(userId, [taskId], cancellationToken)).ContainsKey(taskId)
                ? resource
                : null;
    }

    public Task<CalendarEventResource?> GetByHrefAsync(
        Guid userId, Guid calendarId, string href, CancellationToken cancellationToken = default)
    {
        var user = UserId.CreateFromDatabase(userId);
        var calendar = CalendarId.CreateFromDatabase(calendarId);
        return _context.Set<CalendarEventResource>()
            .AsTracking()
            .FirstOrDefaultAsync(e => e.UserId == user && e.CalendarId == calendar && e.Href == href, cancellationToken);
    }

    internal IQueryable<WorkTask> OwnedTasksQuery(Guid userId, IReadOnlyCollection<Guid> taskIds)
    {
        var user = UserId.CreateFromDatabase(userId);
        var ids = taskIds.Select(WorkTaskId.CreateFromDatabase).ToList();
        return _context.Set<WorkTask>()
            .AsNoTracking()
            .Where(t => ids.Contains(t.Id) && _context.Set<Area>().Any(a => a.Id == t.AreaId && a.UserId == user));
    }

    public async Task<IReadOnlyDictionary<Guid, bool>> OwnedTasksDoneAsync(
        Guid userId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default)
        => (await OwnedTasksQuery(userId, taskIds).Select(t => new { t.Id, t.Status }).ToListAsync(cancellationToken))
            .ToDictionary(t => t.Id.Value, t => t.Status == WorkTaskStatus.Done);

    public void Add(CalendarEventResource resource) => _context.Add(resource);

    public void Remove(CalendarEventResource resource) => _context.Remove(resource);

    private IQueryable<CalendarEventResource> Active(Guid userId)
    {
        var user = UserId.CreateFromDatabase(userId);
        return _context.Set<CalendarEventResource>()
            .Where(e => e.UserId == user && _context.Set<Domain.Calendar>().Any(c => c.Id == e.CalendarId && c.Enabled));
    }
}
