using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Application.Features.Tasks;
using Synap.Domain;
using Synap.Shared.Application;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Application.Features.Inbox;

/// <summary>Cuántas entradas devuelve la bandeja como mucho.</summary>
public static class InboxLimits
{
    // ponytail: sin paginación; la bandeja está para vaciarse. Paginar si alguien llega a este límite.
    public const int MaxEntries = 200;
}

public sealed record InboxView(int Total, IReadOnlyList<InboxEntry> Items);

public sealed record InboxCount(int Total);

/// <summary>specs/bandeja «Consultar la bandeja».</summary>
public sealed record GetInboxQuery : IQuery<InboxView>;

public sealed class GetInboxQueryHandler : IQueryHandler<GetInboxQuery, InboxView>
{
    private readonly IInboxReadRepository _inbox;
    private readonly IUserContext _userContext;

    public GetInboxQueryHandler(IInboxReadRepository inbox, IUserContext userContext)
    {
        _inbox = inbox;
        _userContext = userContext;
    }

    public async Task<Result<InboxView>> Handle(GetInboxQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var items = await _inbox.ListAsync(userId, InboxLimits.MaxEntries, cancellationToken);
        var total = items.Count < InboxLimits.MaxEntries ? items.Count : await _inbox.CountAsync(userId, cancellationToken);
        return Result.Success(new InboxView(total, items));
    }
}

/// <summary>El contador de la navegación (specs/bandeja «[FRONT] Página Bandeja»).</summary>
public sealed record GetInboxCountQuery : IQuery<InboxCount>;

public sealed class GetInboxCountQueryHandler : IQueryHandler<GetInboxCountQuery, InboxCount>
{
    private readonly IInboxReadRepository _inbox;
    private readonly IUserContext _userContext;

    public GetInboxCountQueryHandler(IInboxReadRepository inbox, IUserContext userContext)
    {
        _inbox = inbox;
        _userContext = userContext;
    }

    public async Task<Result<InboxCount>> Handle(GetInboxCountQuery request, CancellationToken cancellationToken)
        => Result.Success(new InboxCount(await _inbox.CountAsync(_userContext.RequireUserId(), cancellationToken)));
}

/// <summary>Qué entrada: <paramref name="Kind"/> es «note» (notas, marcadores y snippets) o «task».</summary>
public sealed record InboxEntryRef(string Kind, Guid Id);

/// <summary>specs/bandeja «Procesar una entrada»: marcarla como procesada sin cambiar nada más.</summary>
public sealed record ProcessInboxEntryCommand(InboxEntryRef Entry) : ICommand;

/// <summary>Ponerla en un elemento no archivado; una nota también sin elemento (<paramref name="AreaId"/> null).</summary>
public sealed record SetInboxEntryAreaCommand(InboxEntryRef Entry, Guid? AreaId) : ICommand;

/// <summary>Convertir una nota de la bandeja en tarea del elemento elegido; la tarea nace fuera.</summary>
public sealed record ConvertInboxNoteToTaskCommand(Guid NoteId, Guid AreaId) : ICommand<Guid>;

/// <summary>
/// Las acciones de la bandeja (bandeja-y-revision-semanal D3). Una entrada ajena o que ya no está
/// en la bandeja responde igual que una inexistente.
/// </summary>
public sealed class InboxCommandHandlers :
    ICommandHandler<ProcessInboxEntryCommand>,
    ICommandHandler<SetInboxEntryAreaCommand>,
    ICommandHandler<ConvertInboxNoteToTaskCommand, Guid>
{
    public static readonly Error EntryNotFound = Error.NotFound("Entrada de la bandeja no encontrada.");
    public static readonly Error InvalidKind = Error.Validation("El tipo de entrada debe ser «note» o «task».");
    public static readonly Error TaskNeedsArea = Error.Validation("Una tarea tiene que estar en un elemento.");

    private readonly INoteWriteRepository _notes;
    private readonly IWorkTaskWriteRepository _tasks;
    private readonly IAreaReadRepository _areas;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public InboxCommandHandlers(
        INoteWriteRepository notes, IWorkTaskWriteRepository tasks, IAreaReadRepository areas, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _notes = notes;
        _tasks = tasks;
        _areas = areas;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result> Handle(ProcessInboxEntryCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        switch (request.Entry.Kind)
        {
            case "note":
                if (await InboxNoteAsync(request.Entry.Id, userId, cancellationToken) is not { } note)
                {
                    return Result.Failure(EntryNotFound);
                }

                note.LeaveInbox();
                break;
            case "task":
                if (await InboxTaskAsync(request.Entry.Id, userId, cancellationToken) is not { } task)
                {
                    return Result.Failure(EntryNotFound);
                }

                task.LeaveInbox();
                break;
            default:
                return Result.Failure(InvalidKind);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> Handle(SetInboxEntryAreaCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        switch (request.Entry.Kind)
        {
            case "note":
            {
                if (await InboxNoteAsync(request.Entry.Id, userId, cancellationToken) is not { } note)
                {
                    return Result.Failure(EntryNotFound);
                }

                AreaId? area = null;
                if (request.AreaId is { } requested)
                {
                    var writable = await TaskAreas.WritableAsync(_areas, userId, requested, Area.ArchivedDestination, cancellationToken);
                    if (writable.IsFailure)
                    {
                        return writable;
                    }

                    area = writable.Value;
                }

                note.SetArea(area);
                note.LeaveInbox();
                break;
            }

            case "task":
            {
                if (request.AreaId is not { } requested)
                {
                    return Result.Failure(TaskNeedsArea);
                }

                if (await InboxTaskAsync(request.Entry.Id, userId, cancellationToken) is not { } task)
                {
                    return Result.Failure(EntryNotFound);
                }

                var writable = await TaskAreas.WritableAsync(_areas, userId, requested, Area.ArchivedDestination, cancellationToken);
                if (writable.IsFailure)
                {
                    return writable;
                }

                task.MoveTo(writable.Value, DateTime.UtcNow);
                task.LeaveInbox();
                break;
            }

            default:
                return Result.Failure(InvalidKind);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<Guid>> Handle(ConvertInboxNoteToTaskCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        if (await InboxNoteAsync(request.NoteId, userId, cancellationToken) is not { } note)
        {
            return Result.Failure<Guid>(EntryNotFound);
        }

        var area = await TaskAreas.WritableAsync(_areas, userId, request.AreaId, Area.ArchivedDestination, cancellationToken);
        if (area.IsFailure)
        {
            return Result.Failure<Guid>(area.Error);
        }

        var task = NoteToTaskConversion.Build(note, area.Value);
        if (task.IsFailure)
        {
            return Result.Failure<Guid>(task.Error);
        }

        await _tasks.CreateAsync(task.Value, cancellationToken);
        _notes.Delete(note);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(task.Value.Id.Value);
    }

    /// <summary>Una nota del usuario que sigue en la bandeja; ajena o ya procesada es una que no existe.</summary>
    private async Task<Note?> InboxNoteAsync(Guid noteId, Guid userId, CancellationToken cancellationToken)
        => await _notes.GetOwnedByUserAsync(noteId, userId, cancellationToken) is { InboxOrigin: not null } note ? note : null;

    private async Task<WorkTask?> InboxTaskAsync(Guid taskId, Guid userId, CancellationToken cancellationToken)
        => await _tasks.GetOwnedAsync(taskId, userId, cancellationToken) is { InboxOrigin: not null } task ? task : null;
}
