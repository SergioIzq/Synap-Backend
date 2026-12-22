using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Domain;

public interface IWorkTaskWriteRepository : IWriteRepository<WorkTask, WorkTaskId>
{
    /// <summary>
    /// Tracked y con su checklist; null cuando no existe o su elemento es de otro usuario. La
    /// propiedad se comprueba en la propia consulta, a través del elemento.
    /// </summary>
    Task<WorkTask?> GetOwnedAsync(Guid taskId, Guid userId, CancellationToken cancellationToken = default);
}

public interface IWorkTaskReadRepository
{
    /// <summary>
    /// Las tareas de un elemento del usuario y, con <paramref name="includeDescendants"/>, las de
    /// todos sus descendientes no archivados. Vacío para un elemento ajeno.
    /// </summary>
    Task<IReadOnlyList<TaskSummary>> ListByAreaAsync(Guid userId, Guid areaId, bool includeDescendants, CancellationToken cancellationToken = default);

    /// <summary>
    /// Las tareas con fecha límite en [<paramref name="from"/>, <paramref name="to"/>], en cualquier
    /// estado, salvo las de elementos archivados o con un ancestro archivado (design.md D9).
    /// </summary>
    Task<IReadOnlyList<TaskSummary>> ListByDueRangeAsync(Guid userId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>
    /// Las tareas de la vista «Hoy» para el día local <paramref name="today"/> (vista-hoy design.md D2):
    /// vencidas no hechas, las que vencen hoy en cualquier estado y las «en curso» sin fecha o con
    /// fecha posterior. Nunca las de elementos archivados o con un ancestro archivado. Con
    /// <paramref name="rootAreaId"/>, solo las de ese ámbito raíz.
    /// </summary>
    Task<IReadOnlyList<TodayTask>> ListForTodayAsync(Guid userId, DateOnly today, Guid? rootAreaId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Las candidatas al plan de <paramref name="day"/> (planificar-mi-dia design.md D4), ya en el
    /// orden en que se colocan: no hechas que vencen ese día o antes, «en curso», o que vencen en los
    /// <see cref="DayPlanner.DaysAhead"/> días siguientes. Sin las de elementos archivados o con un
    /// ancestro archivado; con <paramref name="rootAreaId"/>, solo las de ese ámbito raíz.
    /// </summary>
    Task<IReadOnlyList<PlanCandidate>> ListForPlanAsync(Guid userId, DateOnly day, Guid? rootAreaId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Las tareas sin hacer para el asistente (asistente-tareas-y-plan design.md D1), por fecha
    /// límite, con las que no tienen al final, y después por prioridad: como mucho
    /// <paramref name="limit"/>, y cuántas hay en total. Con algún límite de fecha no entran las que no
    /// tienen; con <paramref name="areaId"/>, solo las de ese elemento y todo lo que contiene; y todas
    /// las <paramref name="words"/> tienen que estar en el título, sin distinguir mayúsculas ni
    /// acentos. Sin las de elementos archivados o con un ancestro archivado.
    /// </summary>
    Task<PendingTasks> ListPendingAsync(
        Guid userId, DateOnly? from, DateOnly? to, Guid? areaId, IReadOnlyList<string> words, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Las tareas del usuario cuyo título o descripción contienen <paramref name="text"/>, sin
    /// distinguir mayúsculas ni acentos (busqueda-global D2). Primero las no hechas y, dentro, las
    /// que coinciden en el título; sin las de elementos archivados o con un ancestro archivado.
    /// </summary>
    Task<IReadOnlyList<TaskSearchHit>> SearchAsync(Guid userId, string text, int limit, CancellationToken cancellationToken = default);

    /// <summary>Títulos y elemento de las tareas indicadas, para el listado de recordatorios.</summary>
    Task<IReadOnlyDictionary<Guid, string>> TitlesAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Una tarea tal como la ven las listas, el tablero y el calendario. <paramref name="AreaColor"/>
/// es el color efectivo: el del elemento o el de su ancestro más cercano que lo tenga.
/// </summary>
public sealed record TaskSummary(
    Guid Id,
    string Title,
    string Status,
    string Priority,
    DateOnly? DueDate,
    Guid AreaId,
    string AreaName,
    string? AreaColor,
    int ChecklistDone,
    int ChecklistTotal,
    DateTime CreatedAt,
    string? Recurrence = null,
    int? EstimatedMinutes = null);

/// <summary>Las primeras tareas sin hacer y cuántas hay en total.</summary>
public sealed record PendingTasks(IReadOnlyList<TaskSummary> Items, int Total);

/// <summary>En qué sección de «Hoy» cae una tarea.</summary>
public enum TodayTaskBucket
{
    Overdue,
    DueToday,
    InProgress,
}

/// <summary>Un resultado de la búsqueda de tareas, con el ámbito raíz al que pertenece su elemento.</summary>
public sealed record TaskSearchHit(TaskSummary Task, Guid RootAreaId, string RootAreaName);

/// <summary>Una tarea de «Hoy», con el ámbito raíz al que pertenece su elemento.</summary>
public sealed record TodayTask(TodayTaskBucket Bucket, TaskSummary Task, Guid RootAreaId, string RootAreaName);

/// <summary>Una tarea que puede entrar en el plan de un día, con el ámbito raíz de su elemento.</summary>
public sealed record PlanCandidate(TaskSummary Task, Guid RootAreaId, string RootAreaName);

public sealed record ChecklistItemView(Guid Id, string Text, bool Done, int Position)
{
    public static ChecklistItemView From(ChecklistItem item) => new(item.Id.Value, item.Text, item.Done, item.Position);
}

/// <summary>El detalle de una tarea, con su checklist y la ruta de su elemento.</summary>
public sealed record TaskDetail(
    Guid Id,
    string Title,
    string? Description,
    string Status,
    string Priority,
    DateOnly? DueDate,
    string? Recurrence,
    int? EstimatedMinutes,
    DateTime? CompletedAt,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    Guid AreaId,
    IReadOnlyList<AreaCrumb> AreaPath,
    IReadOnlyList<ChecklistItemView> Checklist)
{
    public static TaskDetail From(WorkTask task, IReadOnlyList<AreaCrumb> areaPath) => new(
        task.Id.Value,
        task.Title,
        task.Description,
        WorkTaskWire.ToWire(task.Status),
        WorkTaskWire.ToWire(task.Priority),
        task.DueDate,
        task.Recurrence?.ToString(),
        task.EstimatedMinutes,
        task.CompletedAt,
        task.FechaCreacion,
        task.UpdatedAt,
        task.AreaId.Value,
        areaPath,
        task.Checklist.Select(ChecklistItemView.From).ToList());
}
