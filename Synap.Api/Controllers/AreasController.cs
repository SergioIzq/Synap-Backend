using MediatR;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Areas;
using Synap.Application.Features.Tasks;

namespace Synap.Api.Controllers;

/// <summary>
/// El árbol de ámbitos del usuario (specs/ambitos, ambitos-y-tareas design.md D6). Autenticado por la
/// FallbackPolicy global; un id de otro usuario responde 404 como uno inexistente.
/// </summary>
[ApiController]
[Route("api/areas")]
public class AreasController : AbsController
{
    public AreasController(ISender sender) : base(sender)
    {
    }

    /// <summary>Lista plana de los elementos visibles con sus contadores; el front construye el árbol.</summary>
    [HttpGet("tree")]
    public async Task<IActionResult> Tree()
        => await SendAndHandleAsync(new GetAreaTreeQuery());

    [HttpGet("archived")]
    public async Task<IActionResult> Archived()
        => await SendAndHandleAsync(new GetArchivedAreasQuery());

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
        => await SendAndHandleAsync(new GetAreaQuery(id));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] AreaRequest request)
        => await SendAndHandleAsync(new CreateAreaCommand(
            request.ParentId, request.Name, request.Kind, request.Color, request.Icon, request.LevelNames));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] AreaRequest request)
        => await SendAndHandleAsync(new UpdateAreaCommand(id, request.Name, request.Kind, request.Color, request.Icon, request.LevelNames));

    /// <summary><c>parentId</c> null lo convierte en ámbito.</summary>
    [HttpPost("{id:guid}/move")]
    public async Task<IActionResult> Move(Guid id, [FromBody] MoveAreaRequest request)
        => await SendAndHandleAsync(new MoveAreaCommand(id, request.ParentId));

    /// <summary>El orden manual de los ámbitos: todos los no archivados, en su nuevo orden.</summary>
    [HttpPut("order")]
    public async Task<IActionResult> OrderRoots([FromBody] OrderRequest request)
        => await SendAndHandleAsync(new ReorderAreasCommand(null, request.AreaIds ?? []));

    /// <summary>El orden manual de los hijos de un elemento: todos los no archivados, en su nuevo orden.</summary>
    [HttpPut("{id:guid}/children/order")]
    public async Task<IActionResult> OrderChildren(Guid id, [FromBody] OrderRequest request)
        => await SendAndHandleAsync(new ReorderAreasCommand(id, request.AreaIds ?? []));

    [HttpPost("{id:guid}/archive")]
    public async Task<IActionResult> Archive(Guid id)
        => await SendAndHandleAsync(new SetAreaArchivedCommand(id, true));

    [HttpPost("{id:guid}/restore")]
    public async Task<IActionResult> Restore(Guid id)
        => await SendAndHandleAsync(new SetAreaArchivedCommand(id, false));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
        => await SendAndHandleAsync(new DeleteAreaCommand(id));

    [HttpGet("{id:guid}/tasks")]
    public async Task<IActionResult> Tasks(Guid id, [FromQuery] bool includeDescendants = false)
        => await SendAndHandleAsync(new ListAreaTasksQuery(id, includeDescendants));

    public sealed record AreaRequest(
        Guid? ParentId,
        string? Name,
        string? Kind = null,
        string? Color = null,
        string? Icon = null,
        IReadOnlyList<string>? LevelNames = null);

    public sealed record MoveAreaRequest(Guid? ParentId);

    public sealed record OrderRequest(IReadOnlyList<Guid>? AreaIds);
}
