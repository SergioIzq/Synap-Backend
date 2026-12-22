using Dapper;
using Microsoft.EntityFrameworkCore;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Shared.Application.Interfaces;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.Data;

namespace Synap.Infrastructure.Persistence.Data.Tasks;

public sealed class WorkTaskWriteRepository : AbsWriteRepository<WorkTask, WorkTaskId>, IWorkTaskWriteRepository
{
    public WorkTaskWriteRepository(SynapDbContext context) : base(context)
    {
    }

    public Task<WorkTask?> GetOwnedAsync(Guid taskId, Guid userId, CancellationToken cancellationToken = default)
    {
        var id = WorkTaskId.CreateFromDatabase(taskId);
        var owner = UserId.CreateFromDatabase(userId);

        // La propiedad se comprueba en la consulta, a través del elemento: una tarea ajena es
        // exactamente una que no existe (specs/tareas «Las tareas nunca cruzan usuarios»).
        return Context.Set<WorkTask>()
            .AsTracking()
            .Include("_items")
            .Where(t => t.Id == id && Context.Set<Area>().Any(a => a.Id == t.AreaId && a.UserId == owner))
            .FirstOrDefaultAsync(cancellationToken);
    }
}

/// <summary>
/// Lecturas de tareas con Dapper. <c>eff</c> recorre el árbol del usuario de arriba abajo para
/// tener el color efectivo de cada elemento (el suyo o el del ancestro más cercano que lo tenga) y
/// si está archivado él o algún ancestro (design.md D2 y D9).
/// </summary>
public sealed class WorkTaskReadRepository : IWorkTaskReadRepository
{
    private const string EffectiveCte = """
        eff AS (
            SELECT a.id, a.color, (a.archived_at IS NOT NULL) AS archived
            FROM areas a
            WHERE a.user_id = @UserId AND a.parent_id IS NULL
            UNION ALL
            SELECT a.id, COALESCE(a.color, eff.color), eff.archived OR a.archived_at IS NOT NULL
            FROM areas a JOIN eff ON a.parent_id = eff.id
        )
        """;

    private const string SummaryColumns = """
        SELECT t.id AS Id, t.title AS Title, t.status AS Status, t.priority AS Priority,
               t.due_date::timestamp AS DueDate, t.area_id AS AreaId, a.name AS AreaName, eff.color AS AreaColor,
               (SELECT COUNT(*) FILTER (WHERE i.done) FROM task_checklist_items i WHERE i.task_id = t.id)::int AS ChecklistDone,
               (SELECT COUNT(*) FROM task_checklist_items i WHERE i.task_id = t.id)::int AS ChecklistTotal,
               t.created_at AS CreatedAt, t.recurrence AS Recurrence, t.estimated_minutes AS EstimatedMinutes
        FROM tasks t
        JOIN areas a ON a.id = t.area_id
        JOIN eff ON eff.id = t.area_id
        """;

    private readonly IDbConnectionFactory _dbConnectionFactory;

    public WorkTaskReadRepository(IDbConnectionFactory dbConnectionFactory)
    {
        _dbConnectionFactory = dbConnectionFactory;
    }

    public async Task<IReadOnlyList<TaskSummary>> ListByAreaAsync(
        Guid userId, Guid areaId, bool includeDescendants, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        // Con descendientes, el subárbol se corta en los archivados; el propio elemento siempre
        // entra, aunque esté archivado, para que sus tareas sigan consultables (specs/ambitos).
        var sql = $"""
            WITH RECURSIVE {EffectiveCte},
            sub AS (
                SELECT a.id FROM areas a WHERE a.id = @AreaId AND a.user_id = @UserId
                UNION ALL
                SELECT a.id FROM areas a JOIN sub ON a.parent_id = sub.id
                WHERE @IncludeDescendants AND a.archived_at IS NULL
            )
            {SummaryColumns}
            WHERE t.area_id IN (SELECT id FROM sub)
            ORDER BY t.created_at, t.id
            """;

        return await QueryAsync(connection, sql, new { UserId = userId, AreaId = areaId, IncludeDescendants = includeDescendants }, cancellationToken);
    }

    public async Task<IReadOnlyList<TaskSummary>> ListByDueRangeAsync(
        Guid userId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        var sql = $"""
            WITH RECURSIVE {EffectiveCte}
            {SummaryColumns}
            WHERE NOT eff.archived
              AND t.due_date BETWEEN @From::date AND @To::date
            ORDER BY t.due_date, t.priority DESC, t.created_at, t.id
            """;

        return await QueryAsync(
            connection,
            sql,
            new { UserId = userId, From = from.ToDateTime(TimeOnly.MinValue), To = to.ToDateTime(TimeOnly.MinValue) },
            cancellationToken);
    }

    public async Task<IReadOnlyList<TodayTask>> ListForTodayAsync(
        Guid userId, DateOnly today, Guid? rootAreaId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        // La misma pasada por el árbol que el resto de lecturas, llevando además el ámbito raíz de
        // cada elemento para el filtro y para mostrarlo (vista-hoy design.md D2).
        var sql = """
            WITH RECURSIVE eff AS (
                SELECT a.id, a.color, (a.archived_at IS NOT NULL) AS archived, a.id AS root_id, a.name AS root_name
                FROM areas a
                WHERE a.user_id = @UserId AND a.parent_id IS NULL
                UNION ALL
                SELECT a.id, COALESCE(a.color, eff.color), eff.archived OR a.archived_at IS NOT NULL, eff.root_id, eff.root_name
                FROM areas a JOIN eff ON a.parent_id = eff.id
            )
            SELECT CASE
                       WHEN t.due_date < @Today::date THEN 0
                       WHEN t.due_date = @Today::date THEN 1
                       ELSE 2
                   END AS Bucket,
                   t.id AS Id, t.title AS Title, t.status AS Status, t.priority AS Priority,
                   t.due_date::timestamp AS DueDate, t.area_id AS AreaId, a.name AS AreaName, eff.color AS AreaColor,
                   (SELECT COUNT(*) FILTER (WHERE i.done) FROM task_checklist_items i WHERE i.task_id = t.id)::int AS ChecklistDone,
                   (SELECT COUNT(*) FROM task_checklist_items i WHERE i.task_id = t.id)::int AS ChecklistTotal,
                   t.created_at AS CreatedAt, t.recurrence AS Recurrence, t.estimated_minutes AS EstimatedMinutes,
                   eff.root_id AS RootAreaId, eff.root_name AS RootAreaName
            FROM tasks t
            JOIN areas a ON a.id = t.area_id
            JOIN eff ON eff.id = t.area_id
            WHERE NOT eff.archived
              AND (@RootAreaId::uuid IS NULL OR eff.root_id = @RootAreaId::uuid)
              AND (
                    (t.due_date < @Today::date AND t.status <> @Done)
                 OR t.due_date = @Today::date
                 OR (t.status = @InProgress AND (t.due_date IS NULL OR t.due_date > @Today::date))
              )
            ORDER BY Bucket, t.due_date NULLS LAST, t.priority DESC, t.created_at, t.id
            """;

        var rows = await connection.QueryAsync<TodayRow>(new CommandDefinition(
            sql,
            new
            {
                UserId = userId,
                Today = today.ToDateTime(TimeOnly.MinValue),
                RootAreaId = rootAreaId,
                Done = (short)WorkTaskStatus.Done,
                InProgress = (short)WorkTaskStatus.InProgress,
            },
            cancellationToken: cancellationToken));

        return rows.Select(r => new TodayTask(
            (TodayTaskBucket)r.Bucket,
            new TaskSummary(
                r.Id,
                r.Title,
                WorkTaskWire.ToWire((WorkTaskStatus)r.Status),
                WorkTaskWire.ToWire((WorkTaskPriority)r.Priority),
                r.DueDate is { } due ? DateOnly.FromDateTime(due) : null,
                r.AreaId,
                r.AreaName,
                r.AreaColor,
                r.ChecklistDone,
                r.ChecklistTotal,
                DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc),
                r.Recurrence,
                r.EstimatedMinutes),
            r.RootAreaId,
            r.RootAreaName)).ToList();
    }

    public async Task<IReadOnlyList<PlanCandidate>> ListForPlanAsync(
        Guid userId, DateOnly day, Guid? rootAreaId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        // El orden es parte del contrato: es en el que se colocan (specs/planificacion-del-dia «Qué
        // tareas entran en el plan»).
        var sql = """
            WITH RECURSIVE eff AS (
                SELECT a.id, a.color, (a.archived_at IS NOT NULL) AS archived, a.id AS root_id, a.name AS root_name
                FROM areas a
                WHERE a.user_id = @UserId AND a.parent_id IS NULL
                UNION ALL
                SELECT a.id, COALESCE(a.color, eff.color), eff.archived OR a.archived_at IS NOT NULL, eff.root_id, eff.root_name
                FROM areas a JOIN eff ON a.parent_id = eff.id
            )
            SELECT t.id AS Id, t.title AS Title, t.status AS Status, t.priority AS Priority,
                   t.due_date::timestamp AS DueDate, t.area_id AS AreaId, a.name AS AreaName, eff.color AS AreaColor,
                   (SELECT COUNT(*) FILTER (WHERE i.done) FROM task_checklist_items i WHERE i.task_id = t.id)::int AS ChecklistDone,
                   (SELECT COUNT(*) FROM task_checklist_items i WHERE i.task_id = t.id)::int AS ChecklistTotal,
                   t.created_at AS CreatedAt, t.recurrence AS Recurrence, t.estimated_minutes AS EstimatedMinutes,
                   eff.root_id AS RootAreaId, eff.root_name AS RootAreaName
            FROM tasks t
            JOIN areas a ON a.id = t.area_id
            JOIN eff ON eff.id = t.area_id
            WHERE NOT eff.archived
              AND (@RootAreaId::uuid IS NULL OR eff.root_id = @RootAreaId::uuid)
              AND t.status <> @Done
              AND (t.due_date <= @LastDay::date OR t.status = @InProgress)
            ORDER BY CASE WHEN t.due_date <= @Day::date THEN 0 WHEN t.status = @InProgress THEN 1 ELSE 2 END,
                     t.priority DESC, t.due_date NULLS LAST, t.created_at, t.id
            """;

        var rows = await connection.QueryAsync<SearchRow>(new CommandDefinition(
            sql,
            new
            {
                UserId = userId,
                Day = day.ToDateTime(TimeOnly.MinValue),
                LastDay = day.AddDays(DayPlanner.DaysAhead).ToDateTime(TimeOnly.MinValue),
                RootAreaId = rootAreaId,
                Done = (short)WorkTaskStatus.Done,
                InProgress = (short)WorkTaskStatus.InProgress,
            },
            cancellationToken: cancellationToken));

        return rows.Select(r => new PlanCandidate(
            new TaskSummary(
                r.Id,
                r.Title,
                WorkTaskWire.ToWire((WorkTaskStatus)r.Status),
                WorkTaskWire.ToWire((WorkTaskPriority)r.Priority),
                r.DueDate is { } due ? DateOnly.FromDateTime(due) : null,
                r.AreaId,
                r.AreaName,
                r.AreaColor,
                r.ChecklistDone,
                r.ChecklistTotal,
                DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc),
                r.Recurrence,
                r.EstimatedMinutes),
            r.RootAreaId,
            r.RootAreaName)).ToList();
    }

    public async Task<PendingTasks> ListPendingAsync(
        Guid userId, DateOnly? from, DateOnly? to, Guid? areaId, IReadOnlyList<string> words, int limit, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        var sql = $"""
            WITH RECURSIVE {EffectiveCte},
            sub AS (
                SELECT a.id FROM areas a WHERE a.id = @AreaId::uuid AND a.user_id = @UserId
                UNION ALL
                SELECT a.id FROM areas a JOIN sub ON a.parent_id = sub.id
            )
            SELECT p.*, CAST(COUNT(*) OVER () AS int) AS Total
            FROM (
                {SummaryColumns}
                WHERE NOT eff.archived
                  AND t.status <> @Done
                  AND (@AreaId::uuid IS NULL OR t.area_id IN (SELECT id FROM sub))
                  AND (@From::date IS NULL OR t.due_date >= @From::date)
                  AND (@To::date IS NULL OR t.due_date <= @To::date)
                  AND NOT EXISTS (
                      SELECT 1 FROM unnest(@Words) AS w(word)
                      WHERE public.synap_search_text(t.title) NOT LIKE '%' || public.synap_search_text(w.word) || '%')
            ) p
            ORDER BY p.DueDate NULLS LAST, p.Priority DESC, p.CreatedAt, p.Id
            LIMIT @Limit
            """;

        var rows = (await connection.QueryAsync<PendingRow>(new CommandDefinition(
            sql,
            new
            {
                UserId = userId,
                From = from?.ToDateTime(TimeOnly.MinValue),
                To = to?.ToDateTime(TimeOnly.MinValue),
                AreaId = areaId,
                Words = words.Select(EscapeLike).ToArray(),
                Limit = limit,
                Done = (short)WorkTaskStatus.Done,
            },
            cancellationToken: cancellationToken))).ToList();

        return new PendingTasks(
            [.. rows.Select(r => new TaskSummary(
                r.Id,
                r.Title,
                WorkTaskWire.ToWire((WorkTaskStatus)r.Status),
                WorkTaskWire.ToWire((WorkTaskPriority)r.Priority),
                r.DueDate is { } due ? DateOnly.FromDateTime(due) : null,
                r.AreaId,
                r.AreaName,
                r.AreaColor,
                r.ChecklistDone,
                r.ChecklistTotal,
                DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc),
                r.Recurrence,
                r.EstimatedMinutes))],
            rows.Count == 0 ? 0 : rows[0].Total);
    }

    public async Task<IReadOnlyList<TaskSearchHit>> SearchAsync(
        Guid userId, string text, int limit, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        // synap_search_text (migración AddTaskTitleSearch) es unaccent(lower(...)) inmutable: la
        // misma expresión que el índice trigram del título, para que la consulta lo use.
        var sql = """
            WITH RECURSIVE eff AS (
                SELECT a.id, a.color, (a.archived_at IS NOT NULL) AS archived, a.id AS root_id, a.name AS root_name
                FROM areas a
                WHERE a.user_id = @UserId AND a.parent_id IS NULL
                UNION ALL
                SELECT a.id, COALESCE(a.color, eff.color), eff.archived OR a.archived_at IS NOT NULL, eff.root_id, eff.root_name
                FROM areas a JOIN eff ON a.parent_id = eff.id
            ),
            q AS (SELECT '%' || public.synap_search_text(@Text) || '%' AS pattern)
            SELECT t.id AS Id, t.title AS Title, t.status AS Status, t.priority AS Priority,
                   t.due_date::timestamp AS DueDate, t.area_id AS AreaId, a.name AS AreaName, eff.color AS AreaColor,
                   (SELECT COUNT(*) FILTER (WHERE i.done) FROM task_checklist_items i WHERE i.task_id = t.id)::int AS ChecklistDone,
                   (SELECT COUNT(*) FROM task_checklist_items i WHERE i.task_id = t.id)::int AS ChecklistTotal,
                   t.created_at AS CreatedAt, t.recurrence AS Recurrence, t.estimated_minutes AS EstimatedMinutes,
                   eff.root_id AS RootAreaId, eff.root_name AS RootAreaName
            FROM tasks t
            JOIN areas a ON a.id = t.area_id
            JOIN eff ON eff.id = t.area_id
            CROSS JOIN q
            WHERE NOT eff.archived
              AND (public.synap_search_text(t.title) LIKE q.pattern
                   OR public.synap_search_text(COALESCE(t.description, '')) LIKE q.pattern)
            ORDER BY (t.status = @Done),
                     (public.synap_search_text(t.title) LIKE q.pattern) DESC,
                     t.updated_at DESC, t.id
            LIMIT @Limit
            """;

        var rows = await connection.QueryAsync<SearchRow>(new CommandDefinition(
            sql,
            new { UserId = userId, Text = EscapeLike(text), Limit = limit, Done = (short)WorkTaskStatus.Done },
            cancellationToken: cancellationToken));

        return rows.Select(r => new TaskSearchHit(
            new TaskSummary(
                r.Id,
                r.Title,
                WorkTaskWire.ToWire((WorkTaskStatus)r.Status),
                WorkTaskWire.ToWire((WorkTaskPriority)r.Priority),
                r.DueDate is { } due ? DateOnly.FromDateTime(due) : null,
                r.AreaId,
                r.AreaName,
                r.AreaColor,
                r.ChecklistDone,
                r.ChecklistTotal,
                DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc),
                r.Recurrence,
                r.EstimatedMinutes),
            r.RootAreaId,
            r.RootAreaName)).ToList();
    }

    /// <summary>«%», «_» y la barra son comodines de LIKE: se buscan como texto.</summary>
    internal static string EscapeLike(string text)
        => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public async Task<IReadOnlyDictionary<Guid, string>> TitlesAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default)
    {
        if (taskIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        using var connection = _dbConnectionFactory.CreateConnection();
        var rows = await connection.QueryAsync<(Guid Id, string Title)>(new CommandDefinition(
            "SELECT id, title FROM tasks WHERE id = ANY(@Ids)", new { Ids = taskIds.ToArray() }, cancellationToken: cancellationToken));

        return rows.ToDictionary(r => r.Id, r => r.Title);
    }

    private static async Task<IReadOnlyList<TaskSummary>> QueryAsync(
        IDbConnection connection, string sql, object parameters, CancellationToken cancellationToken)
    {
        var rows = await connection.QueryAsync<SummaryRow>(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
        return rows.Select(r => new TaskSummary(
            r.Id,
            r.Title,
            WorkTaskWire.ToWire((WorkTaskStatus)r.Status),
            WorkTaskWire.ToWire((WorkTaskPriority)r.Priority),
            r.DueDate is { } due ? DateOnly.FromDateTime(due) : null,
            r.AreaId,
            r.AreaName,
            r.AreaColor,
            r.ChecklistDone,
            r.ChecklistTotal,
            DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc),
            r.Recurrence,
            r.EstimatedMinutes)).ToList();
    }

    private sealed record SummaryRow(
        Guid Id, string Title, short Status, short Priority, DateTime? DueDate, Guid AreaId, string AreaName, string? AreaColor,
        int ChecklistDone, int ChecklistTotal, DateTime CreatedAt, string? Recurrence, short? EstimatedMinutes);

    private sealed record PendingRow(
        Guid Id, string Title, short Status, short Priority, DateTime? DueDate, Guid AreaId, string AreaName, string? AreaColor,
        int ChecklistDone, int ChecklistTotal, DateTime CreatedAt, string? Recurrence, short? EstimatedMinutes, int Total);

    private sealed record SearchRow(
        Guid Id, string Title, short Status, short Priority, DateTime? DueDate, Guid AreaId, string AreaName, string? AreaColor,
        int ChecklistDone, int ChecklistTotal, DateTime CreatedAt, string? Recurrence, short? EstimatedMinutes, Guid RootAreaId, string RootAreaName);

    private sealed record TodayRow(
        int Bucket, Guid Id, string Title, short Status, short Priority, DateTime? DueDate, Guid AreaId, string AreaName,
        string? AreaColor, int ChecklistDone, int ChecklistTotal, DateTime CreatedAt, string? Recurrence, short? EstimatedMinutes, Guid RootAreaId, string RootAreaName);
}
