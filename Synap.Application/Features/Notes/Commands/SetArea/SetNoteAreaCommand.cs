using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Domain;
using Synap.Shared.Application;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Application.Features.Notes.Commands.SetArea;

/// <summary>
/// specs/knowledge-vault «Una nota puede pertenecer a un elemento»: asigna, cambia o quita (null)
/// el elemento de una nota. Comando propio, como el estado, para no mover su fecha de modificación
/// ni regenerar su embedding (ambitos-y-tareas design.md D5).
/// </summary>
public sealed record SetNoteAreaCommand(Guid NoteId, Guid? AreaId) : ICommand;

public sealed class SetNoteAreaCommandHandler : ICommandHandler<SetNoteAreaCommand>
{
    private readonly INoteWriteRepository _noteWriteRepository;
    private readonly IAreaReadRepository _areaReadRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public SetNoteAreaCommandHandler(
        INoteWriteRepository noteWriteRepository,
        IAreaReadRepository areaReadRepository,
        IUnitOfWork unitOfWork,
        IUserContext userContext)
    {
        _noteWriteRepository = noteWriteRepository;
        _areaReadRepository = areaReadRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result> Handle(SetNoteAreaCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();

        var note = await _noteWriteRepository.GetOwnedByUserAsync(request.NoteId, userId, cancellationToken);
        if (note is null)
        {
            return Result.Failure(Error.NotFound("Nota no encontrada."));
        }

        AreaId? areaId = null;
        if (request.AreaId is { } requested)
        {
            if (await _areaReadRepository.LineageAsync(userId, requested, cancellationToken) is null)
            {
                return Result.Failure(Area.NotFound);
            }

            areaId = AreaId.CreateFromDatabase(requested);
        }

        note.SetArea(areaId);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
