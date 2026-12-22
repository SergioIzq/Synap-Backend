using MediatR;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Journal;

namespace Synap.Api.Controllers;

/// <summary>
/// El diario (specs/diario, diario design.md D2). El día (<c>yyyy-MM-dd</c>) es la clave de cada
/// entrada: guardar crea o sustituye, y un día sin entrada responde 200 con <c>entry</c> nulo.
/// </summary>
[ApiController]
[Route("api/journal")]
public class JournalController : AbsController
{
    public JournalController(ISender sender) : base(sender)
    {
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] DateOnly? from, [FromQuery] DateOnly? to)
        => await SendAndHandleAsync(new ListJournalQuery(from, to));

    [HttpGet("search")]
    public async Task<IActionResult> Search([FromQuery] string? q)
        => await SendAndHandleAsync(new SearchJournalQuery(q));

    [HttpGet("{day}")]
    public async Task<IActionResult> Get(DateOnly day)
        => await SendAndHandleAsync(new GetJournalDayQuery(day));

    [HttpPut("{day}")]
    public async Task<IActionResult> Save(DateOnly day, [FromBody] JournalInput request)
        => await SendAndHandleAsync(new SaveJournalEntryCommand(day, request));

    [HttpDelete("{day}")]
    public async Task<IActionResult> Delete(DateOnly day)
        => await SendAndHandleAsync(new DeleteJournalEntryCommand(day));
}
