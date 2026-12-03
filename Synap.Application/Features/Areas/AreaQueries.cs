using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Areas;

/// <summary>El árbol de ámbitos como lista plana con contadores (ambitos-y-tareas design.md D3).</summary>
public sealed record GetAreaTreeQuery : IQuery<IReadOnlyList<AreaNode>>;

public sealed class GetAreaTreeQueryHandler : IQueryHandler<GetAreaTreeQuery, IReadOnlyList<AreaNode>>
{
    private readonly IAreaReadRepository _areaReadRepository;
    private readonly IUserContext _userContext;

    public GetAreaTreeQueryHandler(IAreaReadRepository areaReadRepository, IUserContext userContext)
    {
        _areaReadRepository = areaReadRepository;
        _userContext = userContext;
    }

    public async Task<Result<IReadOnlyList<AreaNode>>> Handle(GetAreaTreeQuery request, CancellationToken cancellationToken)
        => Result.Success(await _areaReadRepository.TreeAsync(_userContext.RequireUserId(), cancellationToken));
}

/// <summary>La vista de archivados: los elementos que el usuario archivó, con su ruta.</summary>
public sealed record GetArchivedAreasQuery : IQuery<IReadOnlyList<ArchivedArea>>;

public sealed class GetArchivedAreasQueryHandler : IQueryHandler<GetArchivedAreasQuery, IReadOnlyList<ArchivedArea>>
{
    private readonly IAreaReadRepository _areaReadRepository;
    private readonly IUserContext _userContext;

    public GetArchivedAreasQueryHandler(IAreaReadRepository areaReadRepository, IUserContext userContext)
    {
        _areaReadRepository = areaReadRepository;
        _userContext = userContext;
    }

    public async Task<Result<IReadOnlyList<ArchivedArea>>> Handle(GetArchivedAreasQuery request, CancellationToken cancellationToken)
        => Result.Success(await _areaReadRepository.ArchivedAsync(_userContext.RequireUserId(), cancellationToken));
}

/// <summary>
/// La página de un elemento: sus datos, su ruta, si está archivado, sus hijos con contadores y el
/// tipo que se propone para un hijo nuevo (el nivel del ámbito a esa profundidad, si existe).
/// </summary>
public sealed record AreaDetail(
    Guid Id,
    Guid? ParentId,
    string Name,
    string? Kind,
    string? Color,
    string? Icon,
    IReadOnlyList<string>? LevelNames,
    bool Archived,
    DateTime? ArchivedAt,
    IReadOnlyList<AreaCrumb> Path,
    IReadOnlyList<AreaNode> Children,
    string? SuggestedChildKind);

public sealed record GetAreaQuery(Guid AreaId) : IQuery<AreaDetail>;

public sealed class GetAreaQueryHandler : IQueryHandler<GetAreaQuery, AreaDetail>
{
    private readonly IAreaWriteRepository _areaWriteRepository;
    private readonly IAreaReadRepository _areaReadRepository;
    private readonly IUserContext _userContext;

    public GetAreaQueryHandler(IAreaWriteRepository areaWriteRepository, IAreaReadRepository areaReadRepository, IUserContext userContext)
    {
        _areaWriteRepository = areaWriteRepository;
        _areaReadRepository = areaReadRepository;
        _userContext = userContext;
    }

    public async Task<Result<AreaDetail>> Handle(GetAreaQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var area = await _areaWriteRepository.GetOwnedAsync(request.AreaId, userId, cancellationToken);
        var lineage = area is null ? null : await _areaReadRepository.LineageAsync(userId, request.AreaId, cancellationToken);
        if (area is null || lineage is null)
        {
            return Result.Failure<AreaDetail>(Area.NotFound);
        }

        var children = await _areaReadRepository.ChildrenAsync(userId, request.AreaId, cancellationToken);

        // El hijo estará a Depth + 1 pasos del ámbito, que es el nivel de índice Depth.
        var root = lineage.Depth == 0 ? area : await _areaWriteRepository.GetOwnedAsync(lineage.Path[0].Id, userId, cancellationToken);
        var levels = root?.LevelNames;
        var suggested = levels is not null && lineage.Depth < levels.Count ? levels[lineage.Depth] : null;

        return Result.Success(new AreaDetail(
            area.Id.Value,
            area.ParentId?.Value,
            area.Name,
            area.Kind,
            area.Color,
            area.Icon,
            area.LevelNames,
            lineage.Archived,
            area.ArchivedAt,
            lineage.Path,
            children,
            suggested));
    }
}
