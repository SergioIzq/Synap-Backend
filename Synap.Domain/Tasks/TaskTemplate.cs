using SergioIzq.Domain.Kernel.Abstractions;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Synap.Domain;

/// <summary>
/// Una tarea dentro de una plantilla. <paramref name="OffsetDays"/> es su plazo en días respecto a la
/// fecha con la que se usa la plantilla: negativo es antes, 0 ese mismo día y null sin fecha límite.
/// </summary>
public sealed record TaskTemplateItem(
    string Title, string? Description, string Priority, IReadOnlyList<string> Checklist, int? OffsetDays);

/// <summary>Lo que llega de la API para una tarea de la plantilla, sin validar.</summary>
public sealed record TaskTemplateItemInput(
    string? Title, string? Description = null, string? Priority = null, IReadOnlyList<string>? Checklist = null, int? OffsetDays = null);

/// <summary>
/// Un conjunto de tareas que se crean de una vez en un elemento a partir de una fecha
/// (specs/plantillas-tareas). Las tareas creadas no recuerdan de qué plantilla salieron.
/// </summary>
[Table("task_templates")]
public sealed class TaskTemplate : AbsEntity<TaskTemplateId>
{
    public const int MaxNameLength = 100;
    public const int MaxTasks = 50;
    public const int MaxPerUser = 50;
    public const int MaxOffsetDays = 365;

    /// <summary>Evitan desbordar el calendario al sumar días y detectan años mal escritos.</summary>
    public static readonly DateOnly MinDate = new(2000, 1, 1);
    public static readonly DateOnly MaxDate = new(2100, 12, 31);

    public static readonly Error NotFound = Error.NotFound("Plantilla no encontrada.");
    public static readonly Error EmptyName = Error.Validation("El nombre de la plantilla no puede estar vacío.");
    public static readonly Error NameTooLong = Error.Validation($"El nombre de la plantilla no puede superar los {MaxNameLength} caracteres.");
    public static readonly Error NoTasks = Error.Validation("La plantilla tiene que tener al menos una tarea.");
    public static readonly Error TooManyTasks = Error.Validation($"Una plantilla puede tener como mucho {MaxTasks} tareas.");
    public static readonly Error TooMany = Error.Validation($"Puedes tener como mucho {MaxPerUser} plantillas.");
    public static readonly Error InvalidDate = Error.Validation($"Indica una fecha entre {MinDate.Year} y {MaxDate.Year}.");
    private static readonly string OffsetOutOfRange = $"El plazo no puede superar los {MaxOffsetDays} días antes o después.";

    /// <summary>Elemento de relleno para validar una tarea sin crearla en ningún sitio.</summary>
    private static readonly AreaId NoArea = AreaId.CreateFromDatabase(Guid.Empty);

    private TaskTemplate() : base(TaskTemplateId.Create(Guid.NewGuid()).Value)
    {
    }

    private TaskTemplate(TaskTemplateId id, UserId userId) : base(id)
    {
        UserId = userId;
        UpdatedAt = FechaCreacion;
    }

    public UserId UserId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public IReadOnlyList<TaskTemplateItem> Tasks { get; private set; } = [];
    public DateTime UpdatedAt { get; private set; }

    public static Result<TaskTemplate> Create(UserId userId, string? name, IReadOnlyList<TaskTemplateItemInput>? tasks)
    {
        var template = new TaskTemplate(TaskTemplateId.Create(Guid.NewGuid()).Value, userId);
        var edited = template.Edit(name, tasks, template.FechaCreacion);
        return edited.IsFailure ? Result.Failure<TaskTemplate>(edited.Error) : Result.Success(template);
    }

    /// <summary>Sustituye el nombre y la lista completa; si algo no es válido, no cambia nada.</summary>
    public Result Edit(string? name, IReadOnlyList<TaskTemplateItemInput>? tasks, DateTime nowUtc)
    {
        var cleanName = name?.Trim();
        if (string.IsNullOrEmpty(cleanName)) return Result.Failure(EmptyName);
        if (cleanName.Length > MaxNameLength) return Result.Failure(NameTooLong);
        if (tasks is null || tasks.Count == 0) return Result.Failure(NoTasks);
        if (tasks.Count > MaxTasks) return Result.Failure(TooManyTasks);

        var items = new List<TaskTemplateItem>(tasks.Count);
        foreach (var (index, input) in tasks.Index())
        {
            if (input?.OffsetDays is < -MaxOffsetDays or > MaxOffsetDays)
            {
                return Result.Failure(InTask(index, OffsetOutOfRange));
            }

            // Las reglas de una tarea son las de WorkTask (design.md D2): se construye una y se descarta.
            var task = WorkTask.Create(NoArea, input?.Title, input?.Description, null, input?.Priority, null, input?.Checklist);
            if (task.IsFailure)
            {
                return Result.Failure(InTask(index, task.Error.Message));
            }

            items.Add(new TaskTemplateItem(
                task.Value.Title, task.Value.Description, WorkTaskWire.ToWire(task.Value.Priority),
                [.. task.Value.Checklist.Select(i => i.Text)], input?.OffsetDays));
        }

        Name = cleanName;
        Tasks = items;
        UpdatedAt = nowUtc;
        return Result.Success();
    }

    /// <summary>
    /// Las tareas de la plantilla para un elemento a partir de <paramref name="date"/>, sin guardar.
    /// Que el elemento sea del usuario y no esté archivado lo comprueba quien llama.
    /// </summary>
    public Result<IReadOnlyList<WorkTask>> BuildTasks(AreaId areaId, DateOnly date)
    {
        if (date < MinDate || date > MaxDate) return Result.Failure<IReadOnlyList<WorkTask>>(InvalidDate);

        var tasks = new List<WorkTask>(Tasks.Count);
        foreach (var (index, item) in Tasks.Index())
        {
            DateOnly? due = item.OffsetDays is { } days ? date.AddDays(days) : null;
            var task = WorkTask.Create(areaId, item.Title, item.Description, null, item.Priority, due, item.Checklist);
            if (task.IsFailure) return Result.Failure<IReadOnlyList<WorkTask>>(InTask(index, task.Error.Message));
            tasks.Add(task.Value);
        }

        return Result.Success<IReadOnlyList<WorkTask>>(tasks);
    }

    private static Error InTask(int index, string message) => Error.Validation($"Tarea {index + 1}: {message}");
}

public interface ITaskTemplateRepository : IWriteRepository<TaskTemplate, TaskTemplateId>
{
    /// <summary>Tracked; null si no existe o es de otro usuario.</summary>
    Task<TaskTemplate?> GetOwnedAsync(Guid templateId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Sin seguimiento y sin orden garantizado.</summary>
    Task<IReadOnlyList<TaskTemplate>> ListByUserAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<int> CountAsync(Guid userId, CancellationToken cancellationToken = default);
}
