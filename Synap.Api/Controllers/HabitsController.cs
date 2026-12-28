using MediatR;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Habits;

namespace Synap.Api.Controllers;

/// <summary>
/// Los hábitos (specs/habitos, habitos design.md D3). Un hábito ajeno responde 404; marcar y
/// desmarcar un día (<c>yyyy-MM-dd</c>) son idempotentes y devuelven el hábito con sus estadísticas.
/// </summary>
[ApiController]
[Route("api/habits")]
public class HabitsController : AbsController
{
    public HabitsController(ISender sender) : base(sender)
    {
    }

    [HttpGet]
    public async Task<IActionResult> List()
        => await SendAndHandleAsync(new GetHabitsQuery(Archived: false));

    [HttpGet("archived")]
    public async Task<IActionResult> Archived()
        => await SendAndHandleAsync(new GetHabitsQuery(Archived: true));

    /// <summary>Los días de los hábitos activos entre dos fechas (<c>yyyy-MM-dd</c>), como mucho 62 días.</summary>
    [HttpGet("occurrences")]
    public async Task<IActionResult> Occurrences([FromQuery] DateOnly? from, [FromQuery] DateOnly? to)
        => await SendAndHandleAsync(new GetHabitOccurrencesQuery(from, to));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] HabitInput request)
        => await SendAndHandleAsync(new CreateHabitCommand(request));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] HabitInput request)
        => await SendAndHandleAsync(new UpdateHabitCommand(id, request));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
        => await SendAndHandleAsync(new DeleteHabitCommand(id));

    [HttpPost("{id:guid}/archive")]
    public async Task<IActionResult> Archive(Guid id)
        => await SendAndHandleAsync(new ArchiveHabitCommand(id));

    [HttpPost("{id:guid}/restore")]
    public async Task<IActionResult> Restore(Guid id)
        => await SendAndHandleAsync(new RestoreHabitCommand(id));

    [HttpPut("{id:guid}/checks/{day}")]
    public async Task<IActionResult> Check(Guid id, DateOnly day)
        => await SendAndHandleAsync(new SetHabitDayCommand(id, day, Done: true));

    [HttpDelete("{id:guid}/checks/{day}")]
    public async Task<IActionResult> Uncheck(Guid id, DateOnly day)
        => await SendAndHandleAsync(new SetHabitDayCommand(id, day, Done: false));
}
