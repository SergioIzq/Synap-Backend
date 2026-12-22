using Dapper;
using Microsoft.EntityFrameworkCore;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Shared.Application.Interfaces;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.Data;
using System.Text.Json;

namespace Synap.Infrastructure.Persistence.Data.Areas;

public sealed class AreaWriteRepository : AbsWriteRepository<Area, AreaId>, IAreaWriteRepository
{
    public AreaWriteRepository(SynapDbContext context) : base(context)
    {
    }

    public Task<Area?> GetOwnedAsync(Guid areaId, Guid userId, CancellationToken cancellationToken = default)
    {
        var id = AreaId.CreateFromDatabase(areaId);
        var owner = UserId.CreateFromDatabase(userId);
        return Context.Set<Area>().AsTracking().FirstOrDefaultAsync(a => a.Id == id && a.UserId == owner, cancellationToken);
    }

    public Task<bool> SiblingNameExistsAsync(
        Guid userId, Guid? parentId, string nameKey, Guid? exceptAreaId, CancellationToken cancellationToken = default)
    {
        var owner = UserId.CreateFromDatabase(userId);
        var siblings = Context.Set<Area>().Where(a => a.UserId == owner && a.NameKey == nameKey);

        siblings = parentId is { } parent
            ? siblings.Where(a => a.ParentId == AreaId.CreateFromDatabase(parent))
            : siblings.Where(a => a.ParentId == null);

        if (exceptAreaId is { } except)
        {
            var exceptId = AreaId.CreateFromDatabase(except);
            siblings = siblings.Where(a => a.Id != exceptId);
        }

        return siblings.AnyAsync(cancellationToken);
    }

    public async Task<int> NextSiblingPositionAsync(Guid userId, Guid? parentId, CancellationToken cancellationToken = default)
        => (await SiblingsQuery(userId, parentId).MaxAsync(a => (int?)a.Position, cancellationToken) ?? -1) + 1;

    public async Task<IReadOnlyList<Area>> SiblingsAsync(Guid userId, Guid? parentId, CancellationToken cancellationToken = default)
        => await SiblingsQuery(userId, parentId).AsTracking().ToListAsync(cancellationToken);

    private IQueryable<Area> SiblingsQuery(Guid userId, Guid? parentId)
    {
        var owner = UserId.CreateFromDatabase(userId);
        var areas = Context.Set<Area>().Where(a => a.UserId == owner);
        return parentId is { } parent
            ? areas.Where(a => a.ParentId == AreaId.CreateFromDatabase(parent))
            : areas.Where(a => a.ParentId == null);
    }

    public async Task<bool> HasContentAsync(Guid areaId, CancellationToken cancellationToken = default)
    {
        var id = AreaId.CreateFromDatabase(areaId);
        return await Context.Set<Area>().AnyAsync(a => a.ParentId == id, cancellationToken)
            || await Context.Set<WorkTask>().AnyAsync(t => t.AreaId == id, cancellationToken)
            || await Context.Set<Goal>().AnyAsync(g => g.AreaId == id, cancellationToken);
    }
}

/// <summary>
/// Lecturas del árbol con Dapper y CTE recursivas (ambitos-y-tareas design.md D3): una consulta por
/// carga del árbol, a la escala de decenas o pocos cientos de elementos por usuario.
/// </summary>
public sealed class AreaReadRepository : IAreaReadRepository
{
    /// <summary>
    /// Los contadores de cada elemento visible sobre su subárbol visible: <c>visible</c> son los
    /// elementos no archivados ni bajo un archivado; <c>closure</c>, cada par ancestro-descendiente
    /// dentro de ellos (incluido el propio elemento). {0} es el arranque de <c>visible</c>.
    /// </summary>
    private const string CountersSql = """
        WITH RECURSIVE visible AS (
            {0}
            UNION ALL
            SELECT a.id, a.parent_id FROM areas a JOIN visible v ON a.parent_id = v.id WHERE a.archived_at IS NULL
        ),
        closure AS (
            SELECT v.id AS ancestor, v.id AS descendant FROM visible v
            UNION ALL
            SELECT c.ancestor, v.id FROM closure c JOIN visible v ON v.parent_id = c.descendant
        ),
        counts AS (
            SELECT c.ancestor AS id,
                   COUNT(t.id) FILTER (WHERE t.status <> 2)::int AS pending,
                   COUNT(t.id) FILTER (WHERE t.status = 2)::int AS done,
                   COUNT(t.id)::int AS total
            FROM closure c
            LEFT JOIN tasks t ON t.area_id = c.descendant
            GROUP BY c.ancestor
        )
        SELECT a.id AS Id, a.parent_id AS ParentId, a.name AS Name, a.kind AS Kind, a.color AS Color, a.icon AS Icon,
               a.level_names::text AS LevelNames, a.position AS Position, c.pending AS Pending, c.done AS Done, c.total AS Total
        FROM visible v
        JOIN areas a ON a.id = v.id
        JOIN counts c ON c.id = v.id
        {1}
        ORDER BY a.position, a.name_key, a.id
        """;

    private const string LineageSql = """
        WITH RECURSIVE up AS (
            SELECT a.id, a.parent_id, a.name, a.color, a.icon, a.archived_at, 0 AS depth
            FROM areas a
            WHERE a.id = @AreaId AND a.user_id = @UserId
            UNION ALL
            SELECT p.id, p.parent_id, p.name, p.color, p.icon, p.archived_at, up.depth + 1
            FROM areas p JOIN up ON p.id = up.parent_id
        )
        SELECT id AS Id, name AS Name, color AS Color, icon AS Icon, archived_at IS NOT NULL AS Archived
        FROM up
        ORDER BY depth DESC
        """;

    private readonly IDbConnectionFactory _dbConnectionFactory;

    public AreaReadRepository(IDbConnectionFactory dbConnectionFactory)
    {
        _dbConnectionFactory = dbConnectionFactory;
    }

    public async Task<IReadOnlyList<AreaNode>> TreeAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        var sql = string.Format(
            CountersSql,
            "SELECT a.id, a.parent_id FROM areas a WHERE a.user_id = @UserId AND a.parent_id IS NULL AND a.archived_at IS NULL",
            string.Empty);

        return await QueryNodesAsync(connection, sql, new { UserId = userId }, cancellationToken);
    }

    public async Task<IReadOnlyList<AreaNode>> ChildrenAsync(Guid userId, Guid areaId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        var sql = string.Format(
            CountersSql,
            "SELECT a.id, a.parent_id FROM areas a WHERE a.user_id = @UserId AND a.parent_id = @AreaId AND a.archived_at IS NULL",
            "WHERE a.parent_id = @AreaId");

        return await QueryNodesAsync(connection, sql, new { UserId = userId, AreaId = areaId }, cancellationToken);
    }

    public async Task<IReadOnlyList<ArchivedArea>> ArchivedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        const string sql = """
            SELECT a.id AS Id, a.name AS Name, a.kind AS Kind, a.color AS Color, a.icon AS Icon, a.archived_at AS ArchivedAt
            FROM areas a
            WHERE a.user_id = @UserId AND a.archived_at IS NOT NULL
            ORDER BY a.archived_at DESC, a.id
            """;

        var rows = (await connection.QueryAsync<ArchivedRow>(new CommandDefinition(
            sql, new { UserId = userId }, cancellationToken: cancellationToken))).ToList();

        // Una ruta por elemento archivado: son pocos, y así la consulta de ruta es una sola.
        var archived = new List<ArchivedArea>(rows.Count);
        foreach (var row in rows)
        {
            var path = await LineageRowsAsync(connection, userId, row.Id, cancellationToken);
            archived.Add(new ArchivedArea(
                row.Id, row.Name, row.Kind, row.Color, row.Icon, DateTime.SpecifyKind(row.ArchivedAt, DateTimeKind.Utc),
                path.Select(p => new AreaCrumb(p.Id, p.Name, p.Color, p.Icon)).ToList()));
        }

        return archived;
    }

    public async Task<AreaLineage?> LineageAsync(Guid userId, Guid areaId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        var rows = await LineageRowsAsync(connection, userId, areaId, cancellationToken);

        return rows.Count == 0
            ? null
            : new AreaLineage(rows.Select(r => new AreaCrumb(r.Id, r.Name, r.Color, r.Icon)).ToList(), rows.Any(r => r.Archived));
    }

    public async Task<bool> IsInSubtreeAsync(Guid areaId, Guid candidateId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        // Se sube desde el candidato: si en algún momento pasa por el elemento, está en su subárbol.
        const string sql = """
            WITH RECURSIVE up AS (
                SELECT a.id, a.parent_id FROM areas a WHERE a.id = @CandidateId
                UNION ALL
                SELECT p.id, p.parent_id FROM areas p JOIN up ON p.id = up.parent_id
            )
            SELECT EXISTS (SELECT 1 FROM up WHERE id = @AreaId)
            """;

        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            sql, new { AreaId = areaId, CandidateId = candidateId }, cancellationToken: cancellationToken));
    }

    private static async Task<List<LineageRow>> LineageRowsAsync(
        IDbConnection connection, Guid userId, Guid areaId, CancellationToken cancellationToken)
        => (await connection.QueryAsync<LineageRow>(new CommandDefinition(
            LineageSql, new { UserId = userId, AreaId = areaId }, cancellationToken: cancellationToken))).ToList();

    private static async Task<IReadOnlyList<AreaNode>> QueryNodesAsync(
        IDbConnection connection, string sql, object parameters, CancellationToken cancellationToken)
    {
        var rows = await connection.QueryAsync<NodeRow>(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
        return rows.Select(r => new AreaNode(
            r.Id, r.ParentId, r.Name, r.Kind, r.Color, r.Icon, ParseLevels(r.LevelNames), r.Position, r.Pending, r.Done, r.Total)).ToList();
    }

    private static IReadOnlyList<string>? ParseLevels(string? json)
        => json is null ? null : JsonSerializer.Deserialize<List<string>>(json);

    private sealed record NodeRow(
        Guid Id, Guid? ParentId, string Name, string? Kind, string? Color, string? Icon, string? LevelNames, int Position, int Pending, int Done, int Total);

    private sealed record LineageRow(Guid Id, string Name, string? Color, string? Icon, bool Archived);

    private sealed record ArchivedRow(Guid Id, string Name, string? Kind, string? Color, string? Icon, DateTime ArchivedAt);
}
