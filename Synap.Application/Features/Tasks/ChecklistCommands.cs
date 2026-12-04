using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Tasks;

/// <summary>
/// La checklist tras cualquier operación sobre ella: la web la pinta tal cual, con el progreso, sin
/// volver a pedir la tarea (specs/tareas «Marcar un ítem»).
/// </summary>
public sealed record ChecklistView(IReadOnlyList<ChecklistItemView> Items, int Done, int Total)
{
    public static ChecklistView From(WorkTask task)
    {
        var items = task.Checklist.Select(ChecklistItemView.From).ToList();
        return new ChecklistView(items, task.ChecklistDone, items.Count);
    }
}

/// <summary>Un ítem nuevo al final de la checklist.</summary>
public sealed record AddChecklistItemCommand(Guid TaskId, string? Text) : ICommand<ChecklistView>;

/// <summary>Cambiar el texto o la marca de un ítem; null en cualquiera de los dos es «no cambiar».</summary>
public sealed record UpdateChecklistItemCommand(Guid TaskId, Guid ItemId, string? Text, bool? Done) : ICommand<ChecklistView>;

public sealed record DeleteChecklistItemCommand(Guid TaskId, Guid ItemId) : ICommand<ChecklistView>;

/// <summary>El nuevo orden de todos los ítems; cualquier otro conjunto se rechaza.</summary>
public sealed record ReorderChecklistCommand(Guid TaskId, IReadOnlyList<Guid> ItemIds) : ICommand<ChecklistView>;

/// <summary>Los cuatro comparten la carga de la tarea, el guardado y la respuesta.</summary>
public sealed class ChecklistCommandHandlers :
    ICommandHandler<AddChecklistItemCommand, ChecklistView>,
    ICommandHandler<UpdateChecklistItemCommand, ChecklistView>,
    ICommandHandler<DeleteChecklistItemCommand, ChecklistView>,
    ICommandHandler<ReorderChecklistCommand, ChecklistView>
{
    private readonly IWorkTaskWriteRepository _taskWriteRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public ChecklistCommandHandlers(IWorkTaskWriteRepository taskWriteRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _taskWriteRepository = taskWriteRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public Task<Result<ChecklistView>> Handle(AddChecklistItemCommand request, CancellationToken cancellationToken)
        => ApplyAsync(request.TaskId, (task, now) => task.AddItem(request.Text, now), cancellationToken);

    public Task<Result<ChecklistView>> Handle(UpdateChecklistItemCommand request, CancellationToken cancellationToken)
        => ApplyAsync(request.TaskId, (task, now) => task.EditItem(request.ItemId, request.Text, request.Done, now), cancellationToken);

    public Task<Result<ChecklistView>> Handle(DeleteChecklistItemCommand request, CancellationToken cancellationToken)
        => ApplyAsync(request.TaskId, (task, now) => task.RemoveItem(request.ItemId, now), cancellationToken);

    public Task<Result<ChecklistView>> Handle(ReorderChecklistCommand request, CancellationToken cancellationToken)
        => ApplyAsync(request.TaskId, (task, now) => task.Reorder(request.ItemIds ?? [], now), cancellationToken);

    private async Task<Result<ChecklistView>> ApplyAsync(
        Guid taskId, Func<WorkTask, DateTime, Result> operation, CancellationToken cancellationToken)
    {
        var task = await _taskWriteRepository.GetOwnedAsync(taskId, _userContext.RequireUserId(), cancellationToken);
        if (task is null)
        {
            return Result.Failure<ChecklistView>(WorkTask.NotFound);
        }

        var applied = operation(task, DateTime.UtcNow);
        if (applied.IsFailure)
        {
            return Result.Failure<ChecklistView>(applied.Error);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ChecklistView.From(task));
    }
}
