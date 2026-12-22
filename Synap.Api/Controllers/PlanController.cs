using MediatR;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Planning;

namespace Synap.Api.Controllers;

/// <summary>
/// La propuesta de plan para hoy o mañana (specs/planificacion-del-dia, planificar-mi-dia design.md
/// D3). Solo lee: las horas van como «HH:mm» del reloj del usuario, y la pausa es opcional.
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
}
