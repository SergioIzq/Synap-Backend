using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Domain;

public interface IAreaWriteRepository : IWriteRepository<Area, AreaId>
{
    /// <summary>Tracked; null cuando no existe o es de otro usuario: quien llama no distingue.</summary>
    Task<Area?> GetOwnedAsync(Guid areaId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Si ya hay un hermano (mismo padre, null para ámbitos) con esa clave de nombre.</summary>
    Task<bool> SiblingNameExistsAsync(Guid userId, Guid? parentId, string nameKey, Guid? exceptAreaId, CancellationToken cancellationToken = default);

    /// <summary>La posición detrás del último hermano (mismo padre, null para ámbitos), archivados incluidos.</summary>
    Task<int> NextSiblingPositionAsync(Guid userId, Guid? parentId, CancellationToken cancellationToken = default);

    /// <summary>Tracked: todos los hijos de un padre (null para los ámbitos), archivados incluidos.</summary>
    Task<IReadOnlyList<Area>> SiblingsAsync(Guid userId, Guid? parentId, CancellationToken cancellationToken = default);

    /// <summary>Si tiene hijos, tareas u objetivos, archivados o conseguidos incluidos.</summary>
    Task<bool> HasContentAsync(Guid areaId, CancellationToken cancellationToken = default);
}

public interface IAreaReadRepository
{
    /// <summary>
    /// Los elementos no archivados del usuario (ni con un ancestro archivado), en lista plana con
    /// sus contadores agregados por subárbol (design.md D3). El front construye el árbol.
    /// </summary>
    Task<IReadOnlyList<AreaNode>> TreeAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Los elementos que el usuario archivó explícitamente, con su ruta.</summary>
    Task<IReadOnlyList<ArchivedArea>> ArchivedAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// La ruta del elemento desde su ámbito, el propio elemento incluido al final, y si está
    /// archivado (él o algún ancestro). Null si no existe o es de otro usuario.
    /// </summary>
    Task<AreaLineage?> LineageAsync(Guid userId, Guid areaId, CancellationToken cancellationToken = default);

    /// <summary>Si <paramref name="candidateId"/> es <paramref name="areaId"/> o uno de sus descendientes (design.md D3).</summary>
    Task<bool> IsInSubtreeAsync(Guid areaId, Guid candidateId, CancellationToken cancellationToken = default);

    /// <summary>Los hijos no archivados con sus contadores, para las tarjetas de la página de elemento.</summary>
    Task<IReadOnlyList<AreaNode>> ChildrenAsync(Guid userId, Guid areaId, CancellationToken cancellationToken = default);
}

/// <summary>Un elemento del árbol con sus contadores: pendientes (por hacer o en curso), hechas y totales.</summary>
public sealed record AreaNode(
    Guid Id,
    Guid? ParentId,
    string Name,
    string? Kind,
    string? Color,
    string? Icon,
    IReadOnlyList<string>? LevelNames,
    int Position,
    int Pending,
    int Done,
    int Total);

/// <summary>Un paso de la ruta de ancestros.</summary>
public sealed record AreaCrumb(Guid Id, string Name, string? Color, string? Icon);

/// <summary>
/// <paramref name="Path"/> va del ámbito al elemento, ambos incluidos. <paramref name="Archived"/>
/// es true si el elemento o alguno de sus ancestros está archivado (design.md D2).
/// </summary>
public sealed record AreaLineage(IReadOnlyList<AreaCrumb> Path, bool Archived)
{
    public AreaCrumb Self => Path[^1];

    /// <summary>A cuántos pasos está del ámbito: 0 para un ámbito.</summary>
    public int Depth => Path.Count - 1;

    /// <summary>«Montrel › ACME › Web».</summary>
    public string Display => string.Join(" › ", Path.Select(p => p.Name));
}

public sealed record ArchivedArea(Guid Id, string Name, string? Kind, string? Color, string? Icon, DateTime ArchivedAt, IReadOnlyList<AreaCrumb> Path);
