using Dapper;
using Synap.Domain;
using Synap.Shared.Application.Interfaces;
using System.Text.Json;

namespace Synap.Infrastructure.Persistence.Data.Inbox;

/// <summary>
/// La bandeja con Dapper (bandeja-y-revision-semanal D3): unión de notas y tareas con la marca
/// <c>inbox_origin</c>. <c>tree</c> recorre el árbol del usuario para la ruta de cada elemento y,
/// de paso, filtra las tareas por dueño, que les llega a través de su elemento.
/// </summary>
public sealed class InboxReadRepository : IInboxReadRepository
{
    private const string TreeCte = """
        WITH RECURSIVE tree AS (
            SELECT a.id, a.name::text AS path
            FROM areas a
            WHERE a.user_id = @UserId AND a.parent_id IS NULL
            UNION ALL
            SELECT a.id, tree.path || ' › ' || a.name
            FROM areas a JOIN tree ON a.parent_id = tree.id
        )
        """;

    private readonly IDbConnectionFactory _dbConnectionFactory;

    public InboxReadRepository(IDbConnectionFactory dbConnectionFactory)
    {
        _dbConnectionFactory = dbConnectionFactory;
    }

    public async Task<IReadOnlyList<InboxEntry>> ListAsync(Guid userId, int limit, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        var sql = $"""
            {TreeCte}
            SELECT * FROM (
                SELECT 'note' AS Kind, n.id AS Id, n.note_type AS NoteType, n.title AS Title,
                       left(n.content, 200) AS Excerpt, tree.path AS AreaPath, n.inbox_origin AS Origin, n.created_at AS CapturedAt
                FROM notes n
                LEFT JOIN tree ON tree.id = n.area_id
                WHERE n.user_id = @UserId AND n.inbox_origin IS NOT NULL
                UNION ALL
                SELECT 'task', t.id, NULL, t.title, NULL, tree.path, t.inbox_origin, t.created_at
                FROM tasks t
                JOIN tree ON tree.id = t.area_id
                WHERE t.inbox_origin IS NOT NULL
            ) entries
            ORDER BY CapturedAt, Id
            LIMIT @Limit
            """;

        var rows = await connection.QueryAsync<InboxRow>(new CommandDefinition(
            sql, new { UserId = userId, Limit = limit }, cancellationToken: cancellationToken));

        return rows.Select(r => new InboxEntry(
            r.Kind,
            r.Id,
            r.NoteType is null ? null : JsonNamingPolicy.CamelCase.ConvertName(r.NoteType),
            r.Title,
            r.Excerpt,
            r.AreaPath,
            r.Origin.ToLowerInvariant(),
            DateTime.SpecifyKind(r.CapturedAt, DateTimeKind.Utc))).ToList();
    }

    public async Task<int> CountAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        var sql = $"""
            {TreeCte}
            SELECT ((SELECT COUNT(*) FROM notes n WHERE n.user_id = @UserId AND n.inbox_origin IS NOT NULL)
                  + (SELECT COUNT(*) FROM tasks t JOIN tree ON tree.id = t.area_id WHERE t.inbox_origin IS NOT NULL))::int
            """;

        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            sql, new { UserId = userId }, cancellationToken: cancellationToken));
    }

    private sealed record InboxRow(
        string Kind, Guid Id, string? NoteType, string? Title, string? Excerpt, string? AreaPath, string Origin, DateTime CapturedAt);
}
