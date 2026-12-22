using MediatR;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Tasks;

namespace Synap.Api.Controllers;

/// <summary>
/// Las plantillas de tareas (specs/plantillas-tareas, plantillas-de-tareas design.md D3). Una
/// plantilla ajena responde 404 como una inexistente.
/// </summary>
[ApiController]
[Route("api/task-templates")]
public class TaskTemplatesController : AbsController
{
    public TaskTemplatesController(ISender sender) : base(sender)
    {
    }

    [HttpGet]
    public async Task<IActionResult> List()
        => await SendAndHandleAsync(new ListTaskTemplatesQuery());

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] TaskTemplateInput request)
        => await SendAndHandleAsync(new CreateTaskTemplateCommand(request));

    /// <summary>Sustituye el nombre y la lista completa de tareas.</summary>
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] TaskTemplateInput request)
        => await SendAndHandleAsync(new UpdateTaskTemplateCommand(id, request));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
        => await SendAndHandleAsync(new DeleteTaskTemplateCommand(id));

    /// <summary>Crea en el elemento todas las tareas de la plantilla a partir de la fecha, o ninguna.</summary>
    [HttpPost("{id:guid}/apply")]
    public async Task<IActionResult> Apply(Guid id, [FromBody] ApplyTemplateRequest request)
        => await SendAndHandleAsync(new ApplyTaskTemplateCommand(id, request.AreaId, request.Date));

    public sealed record ApplyTemplateRequest(Guid AreaId, DateOnly? Date);
}
