using Microsoft.EntityFrameworkCore;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Infrastructure.Persistence.Data.Tasks;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Data.Journal;

public sealed class JournalRepository : IJournalRepository
{
    private readonly SynapDbContext _context;

    public JournalRepository(SynapDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<JournalEntry>> ListAsync(
        Guid userId, DateOnly? from, DateOnly? to, string? text, int limit, CancellationToken cancellationToken = default)
        => await Query(userId, from, to, text).OrderByDescending(e => e.Day).Take(limit).ToListAsync(cancellationToken);

    internal IQueryable<JournalEntry> Query(Guid userId, DateOnly? from, DateOnly? to, string? text)
    {
        var owner = UserId.CreateFromDatabase(userId);
        var entries = _context.Set<JournalEntry>().AsQueryable();
        if (text is not null)
        {
            // ponytail: recorre las entradas del usuario; índice trigram si algún día se nota (diario design.md D3).
            var escaped = WorkTaskReadRepository.EscapeLike(text);
            entries = _context.Set<JournalEntry>().FromSql(
                $"SELECT * FROM journal_entries WHERE public.synap_search_text(text) LIKE '%' || public.synap_search_text({escaped}) || '%'");
        }

        entries = entries.AsNoTracking().Where(e => e.UserId == owner);
        if (from is { } first) entries = entries.Where(e => e.Day >= first);
        if (to is { } last) entries = entries.Where(e => e.Day <= last);
        return entries;
    }

    public Task SaveAsync(JournalEntry entry, CancellationToken cancellationToken = default)
    {
        var id = entry.Id.Value;
        var owner = entry.UserId.Value;
        var mood = (short?)entry.Mood;

        // Una sola sentencia: dos altas simultáneas del mismo día no chocan, gana la última.
        return _context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO journal_entries (id, user_id, day, text, mood, created_at, updated_at)
            VALUES ({id}, {owner}, {entry.Day}, {entry.Text}, {mood}::smallint, now() AT TIME ZONE 'utc', now() AT TIME ZONE 'utc')
            ON CONFLICT (user_id, day) DO UPDATE
            SET text = EXCLUDED.text, mood = EXCLUDED.mood, updated_at = EXCLUDED.updated_at
            """,
            cancellationToken);
    }

    public Task DeleteAsync(Guid userId, DateOnly day, CancellationToken cancellationToken = default)
        => Query(userId, day, day, null).ExecuteDeleteAsync(cancellationToken);
}
