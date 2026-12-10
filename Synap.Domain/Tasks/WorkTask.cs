using SergioIzq.Domain.Kernel.Abstractions;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Synap.Domain;

/// <summary>
/// Una tarea de un elemento (specs/tareas). Se llama <c>WorkTask</c> para no chocar con
/// <c>System.Threading.Tasks.Task</c> (ambitos-y-tareas design.md D1). No guarda el usuario: la
/// propiedad llega por su elemento, y todas las consultas la filtran a través de él.
///
/// El estado y la checklist son independientes: marcar todos los ítems no completa la tarea, ni
/// completarla marca los ítems (specs/tareas «Estado independiente»).
/// </summary>
[Table("tasks")]
public sealed class WorkTask : AbsEntity<WorkTaskId>
{
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 10_000;
    public const int MaxChecklistItems = 100;

    public static readonly Error NotFound = Error.NotFound("Tarea no encontrada.");
    public static readonly Error EmptyTitle = Error.Validation("El título de la tarea no puede estar vacío.");
    public static readonly Error TitleTooLong = Error.Validation($"El título de la tarea no puede superar los {MaxTitleLength} caracteres.");
    public static readonly Error DescriptionTooLong = Error.Validation($"La descripción no puede superar los {MaxDescriptionLength} caracteres.");
    public static readonly Error InvalidStatus = Error.Validation(
        $"El estado de la tarea debe ser uno de: {string.Join(", ", WorkTaskWire.StatusValues)}.");
    public static readonly Error InvalidPriority = Error.Validation(
        $"La prioridad de la tarea debe ser una de: {string.Join(", ", WorkTaskWire.PriorityValues)}.");
    public static readonly Error ChecklistFull = Error.Validation($"Una checklist puede tener como mucho {MaxChecklistItems} ítems.");
    public static readonly Error ItemNotFound = Error.NotFound("Ítem de la checklist no encontrado.");
    public static readonly Error InvalidOrder = Error.Validation("El nuevo orden tiene que incluir exactamente todos los ítems de la checklist.");

    private readonly List<ChecklistItem> _items = [];

    private WorkTask() : base(WorkTaskId.Create(Guid.NewGuid()).Value)
    {
    }

    private WorkTask(WorkTaskId id, AreaId areaId, string title, string? description, WorkTaskStatus status, WorkTaskPriority priority, DateOnly? dueDate)
        : base(id)
    {
        AreaId = areaId;
        Title = title;
        Description = description;
        Priority = priority;
        DueDate = dueDate;
        UpdatedAt = FechaCreacion;
        ApplyStatus(status, FechaCreacion);
    }

    public AreaId AreaId { get; private set; }
    public string Title { get; private set; } = null!;
    public string? Description { get; private set; }
    public WorkTaskStatus Status { get; private set; }
    public WorkTaskPriority Priority { get; private set; }

    /// <summary>Un día, no un instante: no depende de la zona del usuario (design.md D4).</summary>
    public DateOnly? DueDate { get; private set; }

    /// <summary>Cuándo pasó a «hecha»; null mientras no lo esté.</summary>
    public DateTime? CompletedAt { get; private set; }

    public DateTime UpdatedAt { get; private set; }

    public IReadOnlyList<ChecklistItem> Checklist => _items.OrderBy(i => i.Position).ToList();

    public int ChecklistDone => _items.Count(i => i.Done);

    /// <summary>
    /// <paramref name="status"/> y <paramref name="priority"/> llegan con su nombre de la API; null
    /// es el valor por defecto («por hacer», «media»). Que el elemento sea del usuario y no esté
    /// archivado lo comprueba quien llama.
    /// <paramref name="checklist"/> es la checklist inicial (crear-tarea-con-checklist D1): cada texto
    /// pasa a ser un ítem sin marcar, en el orden recibido, con las mismas reglas que
    /// <see cref="AddItem"/>. Si un ítem no es válido, no se crea la tarea.
    /// </summary>
    public static Result<WorkTask> Create(
        AreaId areaId, string? title, string? description, string? status, string? priority, DateOnly? dueDate,
        IReadOnlyList<string>? checklist = null)
    {
        var fields = Validate(title, description, status, priority);
        if (fields.IsFailure)
        {
            return Result.Failure<WorkTask>(fields.Error);
        }

        // El límite se comprueba antes de construir ningún ítem.
        if (checklist is { Count: > MaxChecklistItems })
        {
            return Result.Failure<WorkTask>(ChecklistFull);
        }

        var (cleanTitle, cleanDescription, parsedStatus, parsedPriority) = fields.Value;
        var task = new WorkTask(
            WorkTaskId.Create(Guid.NewGuid()).Value, areaId, cleanTitle, cleanDescription,
            parsedStatus ?? WorkTaskStatus.Todo, parsedPriority ?? WorkTaskPriority.Medium, dueDate);

        foreach (var text in checklist ?? [])
        {
            // Con la fecha de creación, para que una tarea recién creada no aparezca como editada.
            var item = task.AddItem(text, task.FechaCreacion);
            if (item.IsFailure)
            {
                return Result.Failure<WorkTask>(item.Error);
            }
        }

        return Result.Success(task);
    }

    /// <summary>
    /// Todos los campos a la vez, con la misma validación que la creación. Devuelve si la tarea
    /// acaba de pasar a «hecha», que es cuando hay que cancelar sus recordatorios (design.md D5).
    /// </summary>
    public Result<bool> Edit(string? title, string? description, string? status, string? priority, DateOnly? dueDate, DateTime nowUtc)
    {
        var fields = Validate(title, description, status, priority);
        if (fields.IsFailure)
        {
            return Result.Failure<bool>(fields.Error);
        }

        var (cleanTitle, cleanDescription, parsedStatus, parsedPriority) = fields.Value;
        Title = cleanTitle;
        Description = cleanDescription;
        Priority = parsedPriority ?? WorkTaskPriority.Medium;
        DueDate = dueDate;
        var completed = ApplyStatus(parsedStatus ?? WorkTaskStatus.Todo, nowUtc);
        UpdatedAt = nowUtc;
        return Result.Success(completed);
    }

    /// <summary>Solo el estado. Devuelve si la tarea acaba de pasar a «hecha».</summary>
    public Result<bool> ChangeStatus(string? status, DateTime nowUtc)
    {
        if (WorkTaskWire.ParseStatus(status) is not { } parsed)
        {
            return Result.Failure<bool>(InvalidStatus);
        }

        var completed = ApplyStatus(parsed, nowUtc);
        UpdatedAt = nowUtc;
        return Result.Success(completed);
    }

    /// <summary>Que el destino sea del usuario y no esté archivado lo comprueba quien llama.</summary>
    public void MoveTo(AreaId areaId, DateTime nowUtc)
    {
        AreaId = areaId;
        UpdatedAt = nowUtc;
    }

    public Result<ChecklistItem> AddItem(string? text, DateTime nowUtc)
    {
        if (_items.Count >= MaxChecklistItems)
        {
            return Result.Failure<ChecklistItem>(ChecklistFull);
        }

        var position = _items.Count == 0 ? 0 : _items.Max(i => i.Position) + 1;
        var item = ChecklistItem.Create(Id, text, position);
        if (item.IsFailure)
        {
            return item;
        }

        _items.Add(item.Value);
        UpdatedAt = nowUtc;
        return item;
    }

    /// <summary>Null en <paramref name="text"/> o <paramref name="done"/> es «no cambiar».</summary>
    public Result EditItem(Guid itemId, string? text, bool? done, DateTime nowUtc)
    {
        if (Find(itemId) is not { } item)
        {
            return Result.Failure(ItemNotFound);
        }

        if (text is not null)
        {
            var renamed = item.Rename(text);
            if (renamed.IsFailure)
            {
                return renamed;
            }
        }

        if (done is { } value)
        {
            item.SetDone(value);
        }

        UpdatedAt = nowUtc;
        return Result.Success();
    }

    public Result RemoveItem(Guid itemId, DateTime nowUtc)
    {
        if (Find(itemId) is not { } item)
        {
            return Result.Failure(ItemNotFound);
        }

        _items.Remove(item);
        UpdatedAt = nowUtc;
        return Result.Success();
    }

    /// <summary>
    /// Reescribe las posiciones 0..n-1 en el orden dado. Rechaza cualquier lista que no sea
    /// exactamente el conjunto de ítems de la checklist: un ítem que falte, sobre o se repita
    /// (specs/tareas «Reordenación incompleta»).
    /// </summary>
    public Result Reorder(IReadOnlyList<Guid> itemIds, DateTime nowUtc)
    {
        var current = _items.Select(i => i.Id.Value).ToHashSet();
        if (itemIds.Count != current.Count || itemIds.Distinct().Count() != itemIds.Count || !itemIds.All(current.Contains))
        {
            return Result.Failure(InvalidOrder);
        }

        for (var position = 0; position < itemIds.Count; position++)
        {
            Find(itemIds[position])!.MoveTo(position);
        }

        UpdatedAt = nowUtc;
        return Result.Success();
    }

    private ChecklistItem? Find(Guid itemId) => _items.FirstOrDefault(i => i.Id.Value == itemId);

    /// <summary>Devuelve true solo en la transición a «hecha».</summary>
    private bool ApplyStatus(WorkTaskStatus status, DateTime nowUtc)
    {
        var completed = status == WorkTaskStatus.Done && Status != WorkTaskStatus.Done;
        if (status == WorkTaskStatus.Done && CompletedAt is null)
        {
            CompletedAt = nowUtc;
        }
        else if (status != WorkTaskStatus.Done)
        {
            CompletedAt = null;
        }

        Status = status;
        return completed;
    }

    private static Result<(string Title, string? Description, WorkTaskStatus? Status, WorkTaskPriority? Priority)> Validate(
        string? title, string? description, string? status, string? priority)
    {
        var cleanTitle = title?.Trim() ?? string.Empty;
        if (cleanTitle.Length == 0)
        {
            return Result.Failure<(string, string?, WorkTaskStatus?, WorkTaskPriority?)>(EmptyTitle);
        }

        if (cleanTitle.Length > MaxTitleLength)
        {
            return Result.Failure<(string, string?, WorkTaskStatus?, WorkTaskPriority?)>(TitleTooLong);
        }

        var cleanDescription = string.IsNullOrWhiteSpace(description) ? null : description;
        if (cleanDescription is { Length: > MaxDescriptionLength })
        {
            return Result.Failure<(string, string?, WorkTaskStatus?, WorkTaskPriority?)>(DescriptionTooLong);
        }

        WorkTaskStatus? parsedStatus = null;
        if (status is not null && (parsedStatus = WorkTaskWire.ParseStatus(status)) is null)
        {
            return Result.Failure<(string, string?, WorkTaskStatus?, WorkTaskPriority?)>(InvalidStatus);
        }

        WorkTaskPriority? parsedPriority = null;
        if (priority is not null && (parsedPriority = WorkTaskWire.ParsePriority(priority)) is null)
        {
            return Result.Failure<(string, string?, WorkTaskStatus?, WorkTaskPriority?)>(InvalidPriority);
        }

        return Result.Success<(string, string?, WorkTaskStatus?, WorkTaskPriority?)>((cleanTitle, cleanDescription, parsedStatus, parsedPriority));
    }
}
