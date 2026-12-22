using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Domain;
using Synap.Shared.Application;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Application.Features.Areas;

/// <summary>
/// specs/ambitos: crear un ámbito (<paramref name="ParentId"/> null) o un hijo de un elemento no
/// archivado del usuario. <paramref name="LevelNames"/> solo cuenta para un ámbito.
/// </summary>
public sealed record CreateAreaCommand(
    Guid? ParentId,
    string? Name,
    string? Kind = null,
    string? Color = null,
    string? Icon = null,
    IReadOnlyList<string>? LevelNames = null) : ICommand<Guid>;

public sealed class CreateAreaCommandHandler : ICommandHandler<CreateAreaCommand, Guid>
{
    private readonly IAreaWriteRepository _areaWriteRepository;
    private readonly IAreaReadRepository _areaReadRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public CreateAreaCommandHandler(
        IAreaWriteRepository areaWriteRepository, IAreaReadRepository areaReadRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _areaWriteRepository = areaWriteRepository;
        _areaReadRepository = areaReadRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<Guid>> Handle(CreateAreaCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var owner = UserId.CreateFromDatabase(userId);

        Result<Area> created;
        if (request.ParentId is { } parentId)
        {
            // Un padre ajeno es un padre que no existe (specs/ambitos «Padre ajeno»).
            var parent = await _areaReadRepository.LineageAsync(userId, parentId, cancellationToken);
            if (parent is null)
            {
                return Result.Failure<Guid>(Area.ParentNotFound);
            }

            if (parent.Archived)
            {
                return Result.Failure<Guid>(Area.ArchivedParent);
            }

            created = Area.CreateChild(owner, AreaId.CreateFromDatabase(parentId), request.Name, request.Kind, request.Color, request.Icon);
        }
        else
        {
            created = Area.CreateRoot(owner, request.Name, request.LevelNames, request.Kind, request.Color, request.Icon);
        }

        if (created.IsFailure)
        {
            return Result.Failure<Guid>(created.Error);
        }

        var area = created.Value;
        if (await _areaWriteRepository.SiblingNameExistsAsync(userId, request.ParentId, area.NameKey, null, cancellationToken))
        {
            return Result.Failure<Guid>(Area.DuplicateName);
        }

        // Al final de sus hermanos (specs/ambitos «Nuevo al final»).
        area.PlaceAt(await _areaWriteRepository.NextSiblingPositionAsync(userId, request.ParentId, cancellationToken));
        await _areaWriteRepository.CreateAsync(area, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(area.Id.Value);
    }
}

/// <summary>Nombre, tipo, color, icono y, en un ámbito, sus niveles.</summary>
public sealed record UpdateAreaCommand(
    Guid AreaId,
    string? Name,
    string? Kind = null,
    string? Color = null,
    string? Icon = null,
    IReadOnlyList<string>? LevelNames = null) : ICommand;

public sealed class UpdateAreaCommandHandler : ICommandHandler<UpdateAreaCommand>
{
    private readonly IAreaWriteRepository _areaWriteRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public UpdateAreaCommandHandler(IAreaWriteRepository areaWriteRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _areaWriteRepository = areaWriteRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result> Handle(UpdateAreaCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var area = await _areaWriteRepository.GetOwnedAsync(request.AreaId, userId, cancellationToken);
        if (area is null)
        {
            return Result.Failure(Area.NotFound);
        }

        var edited = area.Edit(request.Name, request.Kind, request.Color, request.Icon, request.LevelNames);
        if (edited.IsFailure)
        {
            return edited;
        }

        if (await _areaWriteRepository.SiblingNameExistsAsync(userId, area.ParentId?.Value, area.NameKey, area.Id.Value, cancellationToken))
        {
            return Result.Failure(Area.DuplicateName);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

/// <summary>
/// Mover bajo otro elemento no archivado del usuario, de cualquier ámbito, o a la raíz con
/// <paramref name="ParentId"/> null. El subárbol, sus tareas y sus notas van con él solos: cuelgan
/// del elemento, no de su posición (specs/ambitos «Editar y mover elementos»).
/// </summary>
public sealed record MoveAreaCommand(Guid AreaId, Guid? ParentId) : ICommand;

public sealed class MoveAreaCommandHandler : ICommandHandler<MoveAreaCommand>
{
    private readonly IAreaWriteRepository _areaWriteRepository;
    private readonly IAreaReadRepository _areaReadRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public MoveAreaCommandHandler(
        IAreaWriteRepository areaWriteRepository, IAreaReadRepository areaReadRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _areaWriteRepository = areaWriteRepository;
        _areaReadRepository = areaReadRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result> Handle(MoveAreaCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var area = await _areaWriteRepository.GetOwnedAsync(request.AreaId, userId, cancellationToken);
        if (area is null)
        {
            return Result.Failure(Area.NotFound);
        }

        AreaId? destination = null;
        if (request.ParentId is { } parentId)
        {
            var parent = await _areaReadRepository.LineageAsync(userId, parentId, cancellationToken);
            if (parent is null)
            {
                return Result.Failure(Area.ParentNotFound);
            }

            if (parent.Archived)
            {
                return Result.Failure(Area.ArchivedDestination);
            }

            // Bajo sí mismo o bajo un descendiente dejaría un ciclo (design.md D3).
            if (await _areaReadRepository.IsInSubtreeAsync(area.Id.Value, parentId, cancellationToken))
            {
                return Result.Failure(Area.CyclicMove);
            }

            destination = AreaId.CreateFromDatabase(parentId);
        }

        if (await _areaWriteRepository.SiblingNameExistsAsync(userId, request.ParentId, area.NameKey, area.Id.Value, cancellationToken))
        {
            return Result.Failure(Area.DuplicateName);
        }

        var changesParent = area.ParentId?.Value != request.ParentId;
        var moved = area.MoveTo(destination);
        if (moved.IsFailure)
        {
            return moved;
        }

        // Bajo otro padre queda al final de sus nuevos hermanos; en el mismo, conserva su sitio.
        if (changesParent)
        {
            area.PlaceAt(await _areaWriteRepository.NextSiblingPositionAsync(userId, request.ParentId, cancellationToken));
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

/// <summary>
/// Orden manual de los hijos de <paramref name="ParentId"/>, o de los ámbitos con null
/// (specs/ambitos): <paramref name="AreaIds"/> son todos los hermanos no archivados en su nuevo orden.
/// Un padre ajeno es un padre que no existe.
/// </summary>
public sealed record ReorderAreasCommand(Guid? ParentId, IReadOnlyList<Guid> AreaIds) : ICommand;

public sealed class ReorderAreasCommandHandler : ICommandHandler<ReorderAreasCommand>
{
    private readonly IAreaWriteRepository _areaWriteRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public ReorderAreasCommandHandler(IAreaWriteRepository areaWriteRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _areaWriteRepository = areaWriteRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result> Handle(ReorderAreasCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        if (request.ParentId is { } parentId && await _areaWriteRepository.GetOwnedAsync(parentId, userId, cancellationToken) is null)
        {
            return Result.Failure(Area.NotFound);
        }

        var siblings = await _areaWriteRepository.SiblingsAsync(userId, request.ParentId, cancellationToken);
        var reordered = Area.Reorder(siblings, request.AreaIds ?? []);
        if (reordered.IsFailure)
        {
            return reordered;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

/// <summary>Archivar (<paramref name="Archived"/> true) o restaurar un elemento con todo su subárbol.</summary>
public sealed record SetAreaArchivedCommand(Guid AreaId, bool Archived) : ICommand;

public sealed class SetAreaArchivedCommandHandler : ICommandHandler<SetAreaArchivedCommand>
{
    private readonly IAreaWriteRepository _areaWriteRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public SetAreaArchivedCommandHandler(IAreaWriteRepository areaWriteRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _areaWriteRepository = areaWriteRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result> Handle(SetAreaArchivedCommand request, CancellationToken cancellationToken)
    {
        var area = await _areaWriteRepository.GetOwnedAsync(request.AreaId, _userContext.RequireUserId(), cancellationToken);
        if (area is null)
        {
            return Result.Failure(Area.NotFound);
        }

        // Archivar no toca las tareas ni sus recordatorios (specs/reminders): solo el elemento.
        if (request.Archived)
        {
            area.Archive(DateTime.UtcNow);
        }
        else
        {
            area.Restore();
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

/// <summary>
/// Solo un elemento sin hijos, tareas ni objetivos, archivados o conseguidos incluidos; sus notas quedan sin elemento por la FK
/// (specs/ambitos «Borrar un elemento vacío»).
/// </summary>
public sealed record DeleteAreaCommand(Guid AreaId) : ICommand;

public sealed class DeleteAreaCommandHandler : ICommandHandler<DeleteAreaCommand>
{
    private readonly IAreaWriteRepository _areaWriteRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public DeleteAreaCommandHandler(IAreaWriteRepository areaWriteRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _areaWriteRepository = areaWriteRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result> Handle(DeleteAreaCommand request, CancellationToken cancellationToken)
    {
        var area = await _areaWriteRepository.GetOwnedAsync(request.AreaId, _userContext.RequireUserId(), cancellationToken);
        if (area is null)
        {
            return Result.Failure(Area.NotFound);
        }

        if (await _areaWriteRepository.HasContentAsync(area.Id.Value, cancellationToken))
        {
            return Result.Failure(Area.HasContent);
        }

        _areaWriteRepository.Delete(area);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
