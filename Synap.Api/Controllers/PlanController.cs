using MediatR;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Planning;

namespace Synap.Api.Controllers;

/// <summary>
/// La propuesta de plan para hoy o mañana y la búsqueda de un hueco (specs/planificacion-del-dia,
/// planificar-mi-dia design.md D3, planificar-al-crear-tarea design.md D1). Solo lee: las horas van como «HH:mm» del reloj del usuario, y la pausa es opcional.
/// </summary>
[ApiController]
[Route("api/plan")]
public class PlanController : AbsController
{
    public PlanController(ISender sender) : base(sender)
    {
    }

    [HttpGet]
    public async Task<IActionResult> Get(
        [FromQuery] DateOnly? date,
        [FromQuery] TimeOnly? from,
        [FromQuery] TimeOnly? to,
        [FromQuery] TimeOnly? breakFrom = null,
        [FromQuery] TimeOnly? breakTo = null,
        [FromQuery] Guid? areaId = null,
        [FromQuery] string? timezone = null)
        => await SendAndHandleAsync(new GetDayPlanQuery(date, from, to, breakFrom, breakTo, areaId, timezone));

    /// <summary>
    /// El primer hueco de <c>minutes</c> desde <c>after</c> (ahora si falta), y si llega después de
    /// <c>dueDate</c>. <c>slot</c> es null si no hay ninguno en los próximos 60 días.
    /// </summary>
    [HttpGet("slot")]
    public async Task<IActionResult> GetSlot(
        [FromQuery] int? minutes,
        [FromQuery] TimeOnly? from,
        [FromQuery] TimeOnly? to,
        [FromQuery] TimeOnly? breakFrom = null,
        [FromQuery] TimeOnly? breakTo = null,
        [FromQuery] bool weekends = false,
        [FromQuery] DateOnly? dueDate = null,
        [FromQuery] DateTimeOffset? after = null,
        [FromQuery] Guid? ignoreEventId = null,
        [FromQuery] string? timezone = null)
        => await SendAndHandleAsync(new GetFirstSlotQuery(
            minutes, from, to, breakFrom, breakTo, weekends, dueDate, after?.UtcDateTime, ignoreEventId, timezone));
}
