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
    IReadOnlyList<string>? Checklist = null) : ICommand<Guid>;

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

        var task = WorkTask.Create(area.Value, request.Title, request.Description, request.Status, request.Priority, request.DueDate, request.Checklist);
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
/// tarea pasó a «hecha», para que la web lo avise (design.md Risks).
/// </summary>
public sealed record TaskStatusChange(string Status, int CancelledReminders);

/// <summary>Todos los campos de una tarea, con la misma validación que la creación.</summary>
public sealed record UpdateTaskCommand(
    Guid TaskId,
    string? Title,
    string? Description,
    string? Status,
    string? Priority,
    DateOnly? DueDate) : ICommand<TaskStatusChange>;

public sealed class UpdateTaskCommandHandler : ICommandHandler<UpdateTaskCommand, TaskStatusChange>
{
    private readonly IWorkTaskWriteRepository _taskWriteRepository;
    private readonly ITaskReminderRepository _taskReminderRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public UpdateTaskCommandHandler(
        IWorkTaskWriteRepository taskWriteRepository, ITaskReminderRepository taskReminderRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _taskWriteRepository = taskWriteRepository;
        _taskReminderRepository = taskReminderRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<TaskStatusChange>> Handle(UpdateTaskCommand request, CancellationToken cancellationToken)
    {
        var task = await _taskWriteRepository.GetOwnedAsync(request.TaskId, _userContext.RequireUserId(), cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskStatusChange>(WorkTask.NotFound);
        }

        var now = DateTime.UtcNow;
        var edited = task.Edit(request.Title, request.Description, request.Status, request.Priority, request.DueDate, now);
        if (edited.IsFailure)
        {
            return Result.Failure<TaskStatusChange>(edited.Error);
        }

        var cancelled = edited.Value ? await TaskReminders.CancelPendingAsync(_taskReminderRepository, task, now, cancellationToken) : 0;
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(new TaskStatusChange(WorkTaskWire.ToWire(task.Status), cancelled));
    }
}

/// <summary>Solo el estado, sin enviar el resto de campos (specs/tareas «Cambio de estado»).</summary>
public sealed record ChangeTaskStatusCommand(Guid TaskId, string? Status) : ICommand<TaskStatusChange>;

public sealed class ChangeTaskStatusCommandHandler : ICommandHandler<ChangeTaskStatusCommand, TaskStatusChange>
{
    private readonly IWorkTaskWriteRepository _taskWriteRepository;
    private readonly ITaskReminderRepository _taskReminderRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public ChangeTaskStatusCommandHandler(
        IWorkTaskWriteRepository taskWriteRepository, ITaskReminderRepository taskReminderRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _taskWriteRepository = taskWriteRepository;
        _taskReminderRepository = taskReminderRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<TaskStatusChange>> Handle(ChangeTaskStatusCommand request, CancellationToken cancellationToken)
    {
        var task = await _taskWriteRepository.GetOwnedAsync(request.TaskId, _userContext.RequireUserId(), cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskStatusChange>(WorkTask.NotFound);
        }

        var now = DateTime.UtcNow;
        var changed = task.ChangeStatus(request.Status, now);
        if (changed.IsFailure)
        {
            return Result.Failure<TaskStatusChange>(changed.Error);
        }

        var cancelled = changed.Value ? await TaskReminders.CancelPendingAsync(_taskReminderRepository, task, now, cancellationToken) : 0;
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(new TaskStatusChange(WorkTaskWire.ToWire(task.Status), cancelled));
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
