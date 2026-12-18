using MediatR;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Inbox;

namespace Synap.Api.Controllers;

/// <summary>
/// La bandeja de entrada (specs/bandeja, bandeja-y-revision-semanal D3). <c>kind</c> es «note» o
/// «task»; una entrada ajena o ya procesada responde 404. Borrar usa los DELETE de notas y tareas.
/// </summary>
[ApiController]
[Route("api/inbox")]
public class InboxController : AbsController
{
    public InboxController(ISender sender) : base(sender)
    {
    }

    [HttpGet]
    public async Task<IActionResult> Get()
        => await SendAndHandleAsync(new GetInboxQuery());

    [HttpGet("count")]
    public async Task<IActionResult> Count()
        => await SendAndHandleAsync(new GetInboxCountQuery());

    [HttpPost("{kind}/{id:guid}/processed")]
    public async Task<IActionResult> Processed(string kind, Guid id)
        => await SendAndHandleAsync(new ProcessInboxEntryCommand(new InboxEntryRef(kind, id)));

    [HttpPost("{kind}/{id:guid}/area")]
    public async Task<IActionResult> SetArea(string kind, Guid id, [FromBody] InboxAreaRequest request)
        => await SendAndHandleAsync(new SetInboxEntryAreaCommand(new InboxEntryRef(kind, id), request.AreaId));

    [HttpPost("note/{id:guid}/to-task")]
    public async Task<IActionResult> ToTask(Guid id, [FromBody] InboxToTaskRequest request)
        => await SendAndHandleAsync(new ConvertInboxNoteToTaskCommand(id, request.AreaId));
}

public sealed record InboxAreaRequest(Guid? AreaId);

public sealed record InboxToTaskRequest(Guid AreaId);
