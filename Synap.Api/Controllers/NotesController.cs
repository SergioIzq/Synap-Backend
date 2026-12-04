using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Notes.Commands.AddTag;
using Synap.Application.Features.Notes.Commands.Create;
using Synap.Application.Features.Notes.Commands.Delete;
using Synap.Application.Features.Notes.Commands.MarkViewed;
using Synap.Application.Features.Notes.Commands.QuickCapture;
using Synap.Application.Features.Notes.Commands.SetArea;
using Synap.Application.Features.Notes.Commands.SetStatus;
using Synap.Application.Features.Notes.Commands.Update;
using Synap.Application.Features.Notes.Queries;
using Synap.Domain;

namespace Synap.Api.Controllers;

/// <summary>
/// No [Authorize] needed on any action here: the global FallbackPolicy (Program.cs) already
/// requires authentication on every endpoint, and the SmartBearer scheme transparently accepts
/// either the session JWT or the personal access token - quick-capture works through the same
/// endpoint shape as everything else, distinguished only by which kind of Bearer the caller sends.
/// </summary>
[ApiController]
[Route("api/notes")]
public class NotesController : AbsController
{
    private readonly ISender _sender;

    public NotesController(ISender sender) : base(sender)
    {
        _sender = sender;
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateNoteCommand command)
        => await SendAndHandleAsync(command);

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateNoteRequest request)
        => await SendAndHandleAsync(new UpdateNoteCommand(id, request.Title, request.Content));

    /// <summary>
    /// Sets, replaces or clears a note's status. Its own endpoint, not part of PUT: a full update
    /// would move the note's last-modified time, and marking a note is not editing it
    /// (note-status design.md Decision 5). A null status clears it.
    /// </summary>
    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> SetStatus(Guid id, [FromBody] SetStatusRequest request)
        => await SendAndHandleAsync(new SetNoteStatusCommand(id, request.Status));

    /// <summary>
    /// Asigna, cambia o quita (areaId null) el elemento de la nota, sin mover su fecha de
    /// modificación (ambitos-y-tareas design.md D5).
    /// </summary>
    [HttpPatch("{id:guid}/area")]
    public async Task<IActionResult> SetArea(Guid id, [FromBody] SetAreaRequest request)
        => await SendAndHandleAsync(new SetNoteAreaCommand(id, request.AreaId));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
        => await SendAndHandleAsync(new DeleteNoteCommand(id));

    [HttpPost("{id:guid}/tags")]
    public async Task<IActionResult> AddTag(Guid id, [FromBody] AddTagRequest request)
        => await SendAndHandleAsync(new AddTagCommand(id, request.TagName));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
        => await SendAndHandleAsync(new GetNoteByIdQuery(id));

    /// <summary>
    /// Paged: returns { items, page, pageSize, totalCount } (pageSize at most 50).
    /// <paramref name="status"/> is a comma-separated list of statuses plus "none" for notes
    /// carrying none ("pending,inProgress", "none", "completed"); omitted means everything except
    /// completed, unmarked notes included (note-status design.md Decision 4).
    /// </summary>
    [HttpGet("search")]
    public async Task<IActionResult> Search(
        [FromQuery] string? q,
        [FromQuery] string? tag,
        [FromQuery] string? type,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = NoteSearchCriteria.DefaultPageSize,
        [FromQuery] string? status = null,
        [FromQuery] Guid? areaId = null)
        => await SendAndHandleAsync(new SearchNotesQuery(q, tag, type, page, pageSize, status, areaId));

    [HttpGet("{id:guid}/related")]
    public async Task<IActionResult> GetRelated(Guid id)
        => await SendAndHandleAsync(new GetRelatedNotesQuery(id));

    /// <summary>
    /// Conexiones de una nota: notas del mismo usuario que se parecen por encima del umbral,
    /// con el tema común cuando al menos dos comparten etiqueta (smart-resurfacing, Decisión 1).
    /// Devuelve 503 si el servicio de análisis no responde.
    /// </summary>
    [HttpGet("{id:guid}/connections")]
    public async Task<IActionResult> GetConnections(Guid id)
    {
        var result = await _sender.Send(new GetNoteConnectionsQuery(id), HttpContext.RequestAborted);
        if (result.IsFailure && result.Error.Code == "ai-service-unavailable")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = result.Error.Message });
        }

        return HandleResult(result);
    }

    /// <summary>
    /// Registra que el usuario ha abierto la nota; actualiza <c>last_viewed_at</c> sin modificar
    /// el contenido ni encolar embedding (smart-resurfacing, Decisión 4).
    /// </summary>
    [HttpPost("{id:guid}/view")]
    public async Task<IActionResult> MarkViewed(Guid id)
        => await SendAndHandleAsync(new MarkNoteViewedCommand(id));

    /// <summary>Used by the iOS Shortcut, authenticated with the personal access token (design.md Decision 3).</summary>
    [HttpPost("quick-capture")]
    [EnableRateLimiting(RateLimitPolicies.AiHeavy)]
    public async Task<IActionResult> QuickCapture([FromBody] QuickCaptureCommand command)
        => await SendAndHandleAsync(command);

    public sealed record UpdateNoteRequest(string? Title, string Content);

    /// <summary>Null clears the status, leaving the note as material rather than work.</summary>
    public sealed record SetStatusRequest(string? Status);

    public sealed record AddTagRequest(string TagName);

    public sealed record SetAreaRequest(Guid? AreaId);
}
