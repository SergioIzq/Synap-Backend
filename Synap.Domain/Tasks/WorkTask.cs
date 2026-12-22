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

    /// <summary>Los límites de la duración estimada, los mismos que los de un bloque de tiempo.</summary>
    public const int MinEstimatedMinutes = 15;
    public const int MaxEstimatedMinutes = 12 * 60;
    public const int EstimateStepMinutes = 15;

    public static readonly Error NotFound = Error.NotFound("Tarea no encontrada.");
    public static readonly Error EmptyTitle = Error.Validation("El título de la tarea no puede estar vacío.");
    public static readonly Error TitleTooLong = Error.Validation($"El título de la tarea no puede superar los {MaxTitleLength} caracteres.");
    public static readonly Error DescriptionTooLong = Error.Validation($"La descripción no puede superar los {MaxDescriptionLength} caracteres.");
    public static readonly Error InvalidStatus = Error.Validation(
        $"El estado de la tarea debe ser uno de: {string.Join(", ", WorkTaskWire.StatusValues)}.");
    public static readonly Error InvalidPriority = Error.Validation(
        $"La prioridad de la tarea debe ser una de: {string.Join(", ", WorkTaskWire.PriorityValues)}.");
    public static readonly Error InvalidEstimate = Error.Validation(
        "La duración estimada tiene que ir de 15 minutos a 12 horas, en múltiplos de 15 minutos.");
    public static readonly Error ChecklistFull = Error.Validation($"Una checklist puede tener como mucho {MaxChecklistItems} ítems.");
    public static readonly Error ItemNotFound = Error.NotFound("Ítem de la checklist no encontrado.");
    public static readonly Error InvalidOrder = Error.Validation("El nuevo orden tiene que incluir exactamente todos los ítems de la checklist.");
    public static readonly Error RecurrenceNeedsDueDate = Error.Validation("Una tarea solo puede repetirse si tiene fecha límite.");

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

    /// <summary>
    /// Cómo se repite (tareas-recurrentes): la misma regla que los recordatorios. Solo puede
    /// tenerla una tarea con fecha límite, que es desde donde se calcula la siguiente ocurrencia.
    /// </summary>
    public Recurrence? Recurrence { get; private set; }

    /// <summary>
    /// Cuánto cree el usuario que le llevará (specs/tareas «Una tarea puede tener una duración
    /// estimada»); null si no la ha estimado.
    /// </summary>
    public int? EstimatedMinutes { get; private set; }

    /// <summary>Cuándo pasó a «hecha»; null mientras no lo esté.</summary>
    public DateTime? CompletedAt { get; private set; }

    public DateTime UpdatedAt { get; private set; }

    /// <summary>
    /// Por dónde llegó la tarea mientras sigue en la bandeja de entrada; null cuando está fuera
    /// (specs/bandeja). La siguiente ocurrencia de una tarea que se repite nace fuera.
    /// </summary>
    public InboxOrigin? InboxOrigin { get; private set; }

    public IReadOnlyList<ChecklistItem> Checklist => _items.OrderBy(i => i.Position).ToList();

    public int ChecklistDone => _items.Count(i => i.Done);

    /// <summary>
    /// <paramref name="status"/> y <paramref name="priority"/> llegan con su nombre de la API; null
    /// es el valor por defecto («por hacer», «media»). Que el elemento sea del usuario y no esté
    /// archivado lo comprueba quien llama.
    /// <paramref name="checklist"/> es la checklist inicial (crear-tarea-con-checklist D1): cada texto
    /// pasa a ser un ítem sin marcar, en el orden recibido, con las mismas reglas que
    /// <see cref="AddItem"/>. Si un ítem no es válido, no se crea la tarea.
    /// <paramref name="recurrence"/> es la repetición con su nombre de la API («daily», «weekly:0»,
    /// «monthly:15»); exige fecha límite.
    /// </summary>
    public static Result<WorkTask> Create(
        AreaId areaId, string? title, string? description, string? status, string? priority, DateOnly? dueDate,
        IReadOnlyList<string>? checklist = null, string? recurrence = null, int? estimatedMinutes = null)
    {
        var fields = Validate(title, description, status, priority);
        if (fields.IsFailure)
        {
            return Result.Failure<WorkTask>(fields.Error);
        }

        var parsedRecurrence = Synap.Domain.Recurrence.ParseOptional(recurrence);
        if (parsedRecurrence.IsFailure)
        {
            return Result.Failure<WorkTask>(parsedRecurrence.Error);
        }

        if (parsedRecurrence.Value is not null && dueDate is null)
        {
            return Result.Failure<WorkTask>(RecurrenceNeedsDueDate);
        }

        if (!IsValidEstimate(estimatedMinutes))
        {
            return Result.Failure<WorkTask>(InvalidEstimate);
        }

        // El límite se comprueba antes de construir ningún ítem.
        if (checklist is { Count: > MaxChecklistItems })
        {
            return Result.Failure<WorkTask>(ChecklistFull);
        }

        var (cleanTitle, cleanDescription, parsedStatus, parsedPriority) = fields.Value;
        var task = new WorkTask(
            WorkTaskId.Create(Guid.NewGuid()).Value, areaId, cleanTitle, cleanDescription,
            parsedStatus ?? WorkTaskStatus.Todo, parsedPriority ?? WorkTaskPriority.Medium, dueDate)
        {
            Recurrence = parsedRecurrence.Value,
            EstimatedMinutes = estimatedMinutes,
        };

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
    /// acaba de pasar a «hecha», que es cuando hay que cancelar sus recordatorios (design.md D5), y
    /// la siguiente ocurrencia si se repetía (tareas-recurrentes D3).
    /// Quitar la fecha límite quita también la repetición que ya tenía; pedir una repetición nueva
    /// sin fecha se rechaza. <paramref name="today"/> es el día local del usuario. Sin
    /// <paramref name="estimatedMinutes"/>, la tarea queda sin duración estimada.
    /// </summary>
    public Result<TaskStatusOutcome> Edit(
        string? title, string? description, string? status, string? priority, DateOnly? dueDate, string? recurrence,
        DateTime nowUtc, DateOnly today, int? estimatedMinutes = null)
    {
        var fields = Validate(title, description, status, priority);
        if (fields.IsFailure)
        {
            return Result.Failure<TaskStatusOutcome>(fields.Error);
        }

        var parsedRecurrence = Synap.Domain.Recurrence.ParseOptional(recurrence);
        if (parsedRecurrence.IsFailure)
        {
            return Result.Failure<TaskStatusOutcome>(parsedRecurrence.Error);
        }

        if (!IsValidEstimate(estimatedMinutes))
        {
            return Result.Failure<TaskStatusOutcome>(InvalidEstimate);
        }

        var newRecurrence = parsedRecurrence.Value;
        if (dueDate is null && newRecurrence is not null)
        {
            // La que ya tenía cae con la fecha (specs/tareas «Quitar la fecha»); una distinta sin
            // fecha no tendría desde dónde calcularse.
            if (newRecurrence != Recurrence)
            {
                return Result.Failure<TaskStatusOutcome>(RecurrenceNeedsDueDate);
            }

            newRecurrence = null;
        }

        var (cleanTitle, cleanDescription, parsedStatus, parsedPriority) = fields.Value;
        Title = cleanTitle;
        Description = cleanDescription;
        Priority = parsedPriority ?? WorkTaskPriority.Medium;
        DueDate = dueDate;
        Recurrence = newRecurrence;
        EstimatedMinutes = estimatedMinutes;
        var outcome = ApplyStatusAndRepeat(parsedStatus ?? WorkTaskStatus.Todo, nowUtc, today);
        UpdatedAt = nowUtc;
        return Result.Success(outcome);
    }

    /// <summary>
    /// Solo el estado. Devuelve si la tarea acaba de pasar a «hecha» y, si se repetía, la
    /// siguiente ocurrencia, que quien llama guarda en la misma unidad de trabajo.
    /// </summary>
    public Result<TaskStatusOutcome> ChangeStatus(string? status, DateTime nowUtc, DateOnly today)
    {
        if (WorkTaskWire.ParseStatus(status) is not { } parsed)
        {
            return Result.Failure<TaskStatusOutcome>(InvalidStatus);
        }

        var outcome = ApplyStatusAndRepeat(parsed, nowUtc, today);
        UpdatedAt = nowUtc;
        return Result.Success(outcome);
    }

    public void PutInInbox(InboxOrigin origin) => InboxOrigin = origin;

    public void LeaveInbox() => InboxOrigin = null;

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

    /// <summary>
    /// Al completar una tarea que se repite, crea la siguiente (tareas-recurrentes D1 y D3): la misma
    /// tarea por hacer, con la checklist sin marcar y la fecha de la regla. La completada pierde la
    /// repetición y queda como historial, así que reabrirla y completarla otra vez no crea otra.
    /// </summary>
    private TaskStatusOutcome ApplyStatusAndRepeat(WorkTaskStatus status, DateTime nowUtc, DateOnly today)
    {
        var completed = ApplyStatus(status, nowUtc);
        if (!completed || Recurrence is not { } recurrence || DueDate is not { } due)
        {
            return new TaskStatusOutcome(completed, null);
        }

        var next = new WorkTask(
            WorkTaskId.Create(Guid.NewGuid()).Value, AreaId, Title, Description, WorkTaskStatus.Todo, Priority,
            recurrence.NextOnOrAfter(due, today))
        {
            Recurrence = recurrence,
            EstimatedMinutes = EstimatedMinutes,
        };

        foreach (var item in Checklist)
        {
            // Textos ya validados y dentro del límite: copiarlos no puede fallar.
            next.AddItem(item.Text, next.FechaCreacion);
        }

        Recurrence = null;
        return new TaskStatusOutcome(true, next);
    }

    private static bool IsValidEstimate(int? minutes)
        => minutes is null || (minutes is >= MinEstimatedMinutes and <= MaxEstimatedMinutes && minutes % EstimateStepMinutes == 0);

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

/// <summary>
/// El resultado de cambiar el estado de una tarea: si acaba de pasar a «hecha» y, si se repetía,
/// la siguiente ocurrencia por guardar (tareas-recurrentes D3).
/// </summary>
public sealed record TaskStatusOutcome(bool JustCompleted, WorkTask? Next);
