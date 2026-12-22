using MediatR;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Calendar.TimeBlocks;
using Synap.Application.Features.Tasks;

namespace Synap.Api.Controllers;

/// <summary>
/// Las tareas y su checklist (specs/tareas, ambitos-y-tareas design.md D6). Una tarea cuyo elemento
/// es de otro usuario responde 404 como una inexistente. Estado y prioridad viajan con su nombre
/// («todo», «inProgress», «done»; «low», «medium», «high») y la fecha límite como «yyyy-MM-dd».
/// </summary>
[ApiController]
[Route("api/tasks")]
public class TasksController : AbsController
{
    public TasksController(ISender sender) : base(sender)
    {
    }

    /// <summary>Las tareas con fecha límite en [dueFrom, dueTo], como mucho 62 días (design.md D9).</summary>
    [HttpGet]
    public async Task<IActionResult> ByDueDate([FromQuery] DateOnly dueFrom, [FromQuery] DateOnly dueTo)
        => await SendAndHandleAsync(new ListTasksByDueQuery(dueFrom, dueTo));

    /// <summary>
    /// Las tareas cuyo título o descripción contienen <paramref name="q"/>, sin distinguir
    /// mayúsculas ni acentos (busqueda-global D2). Menos de dos caracteres devuelve una lista vacía.
    /// </summary>
    [HttpGet("search")]
    public async Task<IActionResult> Search([FromQuery] string? q)
        => await SendAndHandleAsync(new SearchTasksQuery(q));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateTaskRequest request)
        => await SendAndHandleAsync(new CreateTaskCommand(
            request.AreaId, request.Title, request.Description, request.Status, request.Priority, request.DueDate, request.Checklist, request.Recurrence, request.EstimatedMinutes));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
        => await SendAndHandleAsync(new GetTaskQuery(id));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateTaskRequest request)
        => await SendAndHandleAsync(new UpdateTaskCommand(
            id, request.Title, request.Description, request.Status, request.Priority, request.DueDate, request.Recurrence, request.EstimatedMinutes));

    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> ChangeStatus(Guid id, [FromBody] StatusRequest request)
        => await SendAndHandleAsync(new ChangeTaskStatusCommand(id, request.Status));

    [HttpPost("{id:guid}/move")]
    public async Task<IActionResult> Move(Guid id, [FromBody] MoveTaskRequest request)
        => await SendAndHandleAsync(new MoveTaskCommand(id, request.AreaId));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
        => await SendAndHandleAsync(new DeleteTaskCommand(id));

    [HttpPost("{id:guid}/checklist")]
    public async Task<IActionResult> AddItem(Guid id, [FromBody] ChecklistItemRequest request)
        => await SendAndHandleAsync(new AddChecklistItemCommand(id, request.Text));

    [HttpPut("{id:guid}/checklist/order")]
    public async Task<IActionResult> Reorder(Guid id, [FromBody] ReorderRequest request)
        => await SendAndHandleAsync(new ReorderChecklistCommand(id, request.ItemIds ?? []));

    [HttpPut("{id:guid}/checklist/{itemId:guid}")]
    public async Task<IActionResult> UpdateItem(Guid id, Guid itemId, [FromBody] UpdateChecklistItemRequest request)
        => await SendAndHandleAsync(new UpdateChecklistItemCommand(id, itemId, request.Text, request.Done));

    [HttpDelete("{id:guid}/checklist/{itemId:guid}")]
    public async Task<IActionResult> DeleteItem(Guid id, Guid itemId)
        => await SendAndHandleAsync(new DeleteChecklistItemCommand(id, itemId));

    /// <summary>El tiempo reservado para la tarea en los calendarios activos del usuario.</summary>
    [HttpGet("{id:guid}/blocks")]
    public async Task<IActionResult> Blocks(Guid id)
        => await SendAndHandleAsync(new ListTimeBlocksQuery(id));

    /// <summary>
    /// Reserva tiempo creando un evento en el calendario indicado. <c>id</c> lo elige quien llama:
    /// repetir la petición con el mismo devuelve el bloque ya creado (bloques-de-tiempo design.md D2).
    /// </summary>
    [HttpPost("{id:guid}/blocks")]
    public async Task<IActionResult> ReserveBlock(Guid id, [FromBody] ReserveBlockRequest request)
        => await SendAndHandleAsync(new ReserveTimeBlockCommand(
            id, request.Id, request.CalendarId, request.StartUtc.UtcDateTime, request.EndUtc.UtcDateTime));

    public sealed record ReserveBlockRequest(Guid Id, Guid CalendarId, DateTimeOffset StartUtc, DateTimeOffset EndUtc);

    public sealed record CreateTaskRequest(
        Guid AreaId,
        string? Title,
        string? Description = null,
        string? Status = null,
        string? Priority = null,
        DateOnly? DueDate = null,
        IReadOnlyList<string>? Checklist = null,
        string? Recurrence = null,
        int? EstimatedMinutes = null);

    public sealed record UpdateTaskRequest(
        string? Title,
        string? Description = null,
        string? Status = null,
        string? Priority = null,
        DateOnly? DueDate = null,
        string? Recurrence = null,
        int? EstimatedMinutes = null);

    public sealed record StatusRequest(string? Status);

    public sealed record MoveTaskRequest(Guid AreaId);

    public sealed record ChecklistItemRequest(string? Text);

    public sealed record UpdateChecklistItemRequest(string? Text = null, bool? Done = null);

    public sealed record ReorderRequest(IReadOnlyList<Guid>? ItemIds);
}
