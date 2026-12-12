using MediatR;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Today;

namespace Synap.Api.Controllers;

/// <summary>
/// La vista «Hoy» (specs/vista-hoy, design.md D1): vencidas, eventos, lo que vence hoy, en curso,
/// recordatorios y una nota rescatada, en el día local del usuario. Con <c>areaId</c>, solo las
/// tareas y eventos de ese ámbito raíz; uno ajeno, archivado o que no es raíz responde 404.
/// </summary>
[ApiController]
[Route("api/today")]
public class TodayController : AbsController
{
    public TodayController(ISender sender) : base(sender)
    {
    }

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] Guid? areaId = null)
        => await SendAndHandleAsync(new GetTodayQuery(areaId));
}
