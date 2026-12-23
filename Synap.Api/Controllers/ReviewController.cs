using MediatR;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Inbox;

namespace Synap.Api.Controllers;

/// <summary>
/// La revisión semanal guiada (specs/revision-semanal, bandeja-y-revision-semanal D4): bandeja,
/// tareas vencidas, tareas de los próximos 7 días y notas en curso o en pausa, en el día local del
/// usuario, y el registro de la última revisión completada.
/// </summary>
[ApiController]
[Route("api/review")]
public class ReviewController : AbsController
{
    public ReviewController(ISender sender) : base(sender)
    {
    }

    [HttpGet]
    public async Task<IActionResult> Get()
        => await SendAndHandleAsync(new GetReviewQuery());

    /// <summary>El paso «Dinero», aparte para que Kash no retrase los demás.</summary>
    [HttpGet("money")]
    public async Task<IActionResult> GetMoney()
        => await SendAndHandleAsync(new GetReviewMoneyQuery());

    [HttpPost("complete")]
    public async Task<IActionResult> Complete()
        => await SendAndHandleAsync(new CompleteReviewCommand());
}
