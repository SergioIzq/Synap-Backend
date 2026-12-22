using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Domain;
using Synap.Shared.Application;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Application.Features.Tasks;

/// <summary>
/// specs/tareas «Una tarea pertenece a un elemento». <paramref name="Status"/> y
/// <paramref name="Priority"/> van con su nombre de la API («todo», «inProgress», «done»;
/// «low», «medium», «high»); null es el valor por defecto.
/// </summary>
public sealed record CreateTaskCommand(
    Guid AreaId,
    string? Title,
    string? Description = null,
    string? Status = null,
    string? Priority = null,
    DateOnly? DueDate = null,
    IReadOnlyList<string>? Checklist = null,
    string? Recurrence = null,
    int? EstimatedMinutes = null) : ICommand<Guid>;

public sealed class CreateTaskCommandHandler : ICommandHandler<CreateTaskCommand, Guid>
{
    private readonly IWorkTaskWriteRepository _taskWriteRepository;
    private readonly IAreaReadRepository _areaReadRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public CreateTaskCommandHandler(
        IWorkTaskWriteRepository taskWriteRepository, IAreaReadRepository areaReadRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _taskWriteRepository = taskWriteRepository;
        _areaReadRepository = areaReadRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<Guid>> Handle(CreateTaskCommand request, CancellationToken cancellationToken)
    {
        var area = await TaskAreas.WritableAsync(_areaReadRepository, _userContext.RequireUserId(), request.AreaId, Area.ArchivedParent, cancellationToken);
        if (area.IsFailure)
        {
            return Result.Failure<Guid>(area.Error);
        }

        var task = WorkTask.Create(area.Value, request.Title, request.Description, request.Status, request.Priority, request.DueDate, request.Checklist, request.Recurrence, request.EstimatedMinutes);
        if (task.IsFailure)
        {
            return Result.Failure<Guid>(task.Error);
        }

        await _taskWriteRepository.CreateAsync(task.Value, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(task.Value.Id.Value);
    }
}

/// <summary>
/// Lo que devuelve un cambio de estado: cuántos recordatorios pendientes se cancelaron porque la
/// tarea pasó a «hecha», para que la web lo avise (design.md Risks), y la siguiente ocurrencia si
/// la tarea se repetía (tareas-recurrentes D4), para que la web la muestre sin otra petición.
/// </summary>
public sealed record TaskStatusChange(string Status, int CancelledReminders, TaskOccurrence? NextOccurrence = null);

/// <summary>La tarea creada al completar una que se repite.</summary>
public sealed record TaskOccurrence(Guid Id, DateOnly DueDate);

/// <summary>
/// Todos los campos de una tarea, con la misma validación que la creación. Una
/// <paramref name="Recurrence"/> null deja la tarea sin repetición, y un
/// <paramref name="EstimatedMinutes"/> null, sin duración estimada.
/// </summary>
public sealed record UpdateTaskCommand(
    Guid TaskId,
    string? Title,
    string? Description,
    string? Status,
    string? Priority,
    DateOnly? DueDate,
    string? Recurrence = null,
    int? EstimatedMinutes = null) : ICommand<TaskStatusChange>;

public sealed class UpdateTaskCommandHandler : ICommandHandler<UpdateTaskCommand, TaskStatusChange>
{
    private readonly IWorkTaskWriteRepository _taskWriteRepository;
    private readonly ITaskReminderRepository _taskReminderRepository;
    private readonly IUserReadRepository _userReadRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public UpdateTaskCommandHandler(
        IWorkTaskWriteRepository taskWriteRepository, ITaskReminderRepository taskReminderRepository, IUserReadRepository userReadRepository,
        IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _taskWriteRepository = taskWriteRepository;
        _taskReminderRepository = taskReminderRepository;
        _userReadRepository = userReadRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<TaskStatusChange>> Handle(UpdateTaskCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var task = await _taskWriteRepository.GetOwnedAsync(request.TaskId, userId, cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskStatusChange>(WorkTask.NotFound);
        }

        var now = DateTime.UtcNow;
        var today = await TaskOutcomes.TodayAsync(_userReadRepository, userId, now, cancellationToken);
        var edited = task.Edit(request.Title, request.Description, request.Status, request.Priority, request.DueDate, request.Recurrence, now, today, request.EstimatedMinutes);
        if (edited.IsFailure)
        {
            return Result.Failure<TaskStatusChange>(edited.Error);
        }

        var change = await TaskOutcomes.ApplyAsync(_taskWriteRepository, _taskReminderRepository, task, edited.Value, now, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(change);
    }
}

/// <summary>Solo el estado, sin enviar el resto de campos (specs/tareas «Cambio de estado»).</summary>
public sealed record ChangeTaskStatusCommand(Guid TaskId, string? Status) : ICommand<TaskStatusChange>;

public sealed class ChangeTaskStatusCommandHandler : ICommandHandler<ChangeTaskStatusCommand, TaskStatusChange>
{
    private readonly IWorkTaskWriteRepository _taskWriteRepository;
    private readonly ITaskReminderRepository _taskReminderRepository;
    private readonly IUserReadRepository _userReadRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public ChangeTaskStatusCommandHandler(
        IWorkTaskWriteRepository taskWriteRepository, ITaskReminderRepository taskReminderRepository, IUserReadRepository userReadRepository,
        IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _taskWriteRepository = taskWriteRepository;
        _taskReminderRepository = taskReminderRepository;
        _userReadRepository = userReadRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<TaskStatusChange>> Handle(ChangeTaskStatusCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var task = await _taskWriteRepository.GetOwnedAsync(request.TaskId, userId, cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskStatusChange>(WorkTask.NotFound);
        }

        var now = DateTime.UtcNow;
        var today = await TaskOutcomes.TodayAsync(_userReadRepository, userId, now, cancellationToken);
        var changed = task.ChangeStatus(request.Status, now, today);
        if (changed.IsFailure)
        {
            return Result.Failure<TaskStatusChange>(changed.Error);
        }

        var change = await TaskOutcomes.ApplyAsync(_taskWriteRepository, _taskReminderRepository, task, changed.Value, now, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(change);
    }
}

/// <summary>A otro elemento no archivado del usuario, con su checklist.</summary>
public sealed record MoveTaskCommand(Guid TaskId, Guid AreaId) : ICommand;

public sealed class MoveTaskCommandHandler : ICommandHandler<MoveTaskCommand>
{
    private readonly IWorkTaskWriteRepository _taskWriteRepository;
    private readonly IAreaReadRepository _areaReadRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public MoveTaskCommandHandler(
        IWorkTaskWriteRepository taskWriteRepository, IAreaReadRepository areaReadRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _taskWriteRepository = taskWriteRepository;
        _areaReadRepository = areaReadRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result> Handle(MoveTaskCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var task = await _taskWriteRepository.GetOwnedAsync(request.TaskId, userId, cancellationToken);
        if (task is null)
        {
            return Result.Failure(WorkTask.NotFound);
        }

        var area = await TaskAreas.WritableAsync(_areaReadRepository, userId, request.AreaId, Area.ArchivedDestination, cancellationToken);
        if (area.IsFailure)
        {
            return area;
        }

        task.MoveTo(area.Value, DateTime.UtcNow);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

/// <summary>Con su checklist; sus recordatorios quedan en pie sin enlace (specs/reminders).</summary>
public sealed record DeleteTaskCommand(Guid TaskId) : ICommand;

public sealed class DeleteTaskCommandHandler : ICommandHandler<DeleteTaskCommand>
{
    private readonly IWorkTaskWriteRepository _taskWriteRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public DeleteTaskCommandHandler(IWorkTaskWriteRepository taskWriteRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _taskWriteRepository = taskWriteRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result> Handle(DeleteTaskCommand request, CancellationToken cancellationToken)
    {
        var task = await _taskWriteRepository.GetOwnedAsync(request.TaskId, _userContext.RequireUserId(), cancellationToken);
        if (task is null)
        {
            return Result.Failure(WorkTask.NotFound);
        }

        _taskWriteRepository.Delete(task);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

/// <summary>Dónde puede vivir una tarea: un elemento del usuario que no esté archivado.</summary>
internal static class TaskAreas
{
    public static async Task<Result<AreaId>> WritableAsync(
        IAreaReadRepository areaReadRepository, Guid userId, Guid areaId, Error whenArchived, CancellationToken cancellationToken)
    {
        // Un elemento ajeno es uno que no existe (specs/tareas «Elemento destino ajeno»).
        var lineage = await areaReadRepository.LineageAsync(userId, areaId, cancellationToken);
        if (lineage is null)
        {
            return Result.Failure<AreaId>(Area.NotFound);
        }

        return lineage.Archived ? Result.Failure<AreaId>(whenArchived) : Result.Success(AreaId.CreateFromDatabase(areaId));
    }
}

/// <summary>Lo que sigue a un cambio de estado: recordatorios cancelados y siguiente ocurrencia.</summary>
internal static class TaskOutcomes
{
    /// <summary>El día local del usuario, desde el que se calcula la siguiente ocurrencia (tareas-recurrentes D2).</summary>
    public static async Task<DateOnly> TodayAsync(
        IUserReadRepository userReadRepository, Guid userId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var settings = await userReadRepository.GetReminderSettingsAsync(userId, cancellationToken);
        return DateOnly.FromDateTime(UserClock.ToLocal(nowUtc, settings?.Timezone));
    }

    /// <summary>
    /// Cancela los recordatorios y añade la siguiente ocurrencia sin guardar: quien llama guarda todo
    /// en la misma unidad de trabajo que el cambio de estado.
    /// </summary>
    public static async Task<TaskStatusChange> ApplyAsync(
        IWorkTaskWriteRepository taskWriteRepository, ITaskReminderRepository taskReminderRepository, WorkTask task,
        TaskStatusOutcome outcome, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var cancelled = outcome.JustCompleted
            ? await TaskReminders.CancelPendingAsync(taskReminderRepository, task, nowUtc, cancellationToken)
            : 0;

        TaskOccurrence? next = null;
        if (outcome.Next is { DueDate: { } due } created)
        {
            await taskWriteRepository.CreateAsync(created, cancellationToken);
            next = new TaskOccurrence(created.Id.Value, due);
        }

        return new TaskStatusChange(WorkTaskWire.ToWire(task.Status), cancelled, next);
    }
}

/// <summary>ambitos-y-tareas design.md D5: completar una tarea cancela sus recordatorios pendientes.</summary>
internal static class TaskReminders
{
    /// <summary>
    /// Se cancelan en la misma unidad de trabajo que el cambio de estado: o se guardan los dos o
    /// ninguno. Reabrir la tarea no los restaura (specs/reminders «Tarea reabierta»).
    /// </summary>
    public static async Task<int> CancelPendingAsync(
        ITaskReminderRepository repository, WorkTask task, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var pending = await repository.ListPendingForTaskAsync(task.Id.Value, cancellationToken);
        foreach (var reminder in pending)
        {
            reminder.CancelForCompletedTask(nowUtc);
        }

        return pending.Count;
    }
}
