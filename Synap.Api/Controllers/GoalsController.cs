using MediatR;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Synap.Application.Features.Goals;

namespace Synap.Api.Controllers;

/// <summary>
/// Los objetivos de los elementos (specs/objetivos, objetivos-en-ambitos design.md D4). Un objetivo
/// ajeno responde 404 como uno inexistente. Se listan y se crean en su elemento.
/// </summary>
[ApiController]
[Route("api")]
public class GoalsController : AbsController
{
    public GoalsController(ISender sender) : base(sender)
    {
    }

    [HttpGet("areas/{areaId:guid}/goals")]
    public async Task<IActionResult> List(Guid areaId)
        => await SendAndHandleAsync(new ListAreaGoalsQuery(areaId));

    /// <summary><c>measure</c> («tasks» o «value») solo se elige aquí.</summary>
    [HttpPost("areas/{areaId:guid}/goals")]
    public async Task<IActionResult> Create(Guid areaId, [FromBody] CreateGoalRequest request)
        => await SendAndHandleAsync(new CreateGoalCommand(areaId, request.Measure, new GoalInput(
            request.Title, request.Description, request.TargetDate, request.StartValue, request.TargetValue, request.Unit, request.TaskIds, request.KashGoalId)));

    /// <summary><c>taskIds</c> sustituye las tareas vinculadas; ausente, no las cambia. <c>kashGoalId</c> lo vincula a ese ahorro.</summary>
    [HttpPut("goals/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] GoalInput request)
        => await SendAndHandleAsync(new UpdateGoalCommand(id, request));

    [HttpPut("goals/{id:guid}/value")]
    public async Task<IActionResult> SetValue(Guid id, [FromBody] GoalValueRequest request)
        => await SendAndHandleAsync(new SetGoalValueCommand(id, request.Value));

    [HttpPost("goals/{id:guid}/achieve")]
    public async Task<IActionResult> Achieve(Guid id)
        => await SendAndHandleAsync(new SetGoalAchievedCommand(id, true));

    [HttpPost("goals/{id:guid}/reopen")]
    public async Task<IActionResult> Reopen(Guid id)
        => await SendAndHandleAsync(new SetGoalAchievedCommand(id, false));

    /// <summary>Los ahorros de Kash que se pueden elegir (objetivos-con-ahorro-kash).</summary>
    [HttpGet("goals/kash")]
    public async Task<IActionResult> KashGoals()
        => await SendAndHandleAsync(new ListKashGoalsQuery());

    /// <summary>Trae de Kash los valores de los objetivos vinculados y sin conseguir del elemento.</summary>
    [HttpPost("areas/{areaId:guid}/goals/kash-sync")]
    public async Task<IActionResult> SyncKash(Guid areaId)
        => await SendAndHandleAsync(new SyncAreaKashGoalsCommand(areaId));

    [HttpDelete("goals/{id:guid}/kash")]
    public async Task<IActionResult> UnlinkKash(Guid id)
        => await SendAndHandleAsync(new UnlinkKashGoalCommand(id));

    [HttpDelete("goals/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
        => await SendAndHandleAsync(new DeleteGoalCommand(id));

    public sealed record CreateGoalRequest(
        string? Measure,
        string? Title,
        string? Description = null,
        DateOnly? TargetDate = null,
        decimal? StartValue = null,
        decimal? TargetValue = null,
        string? Unit = null,
        IReadOnlyList<Guid>? TaskIds = null,
        Guid? KashGoalId = null);

    public sealed record GoalValueRequest(decimal? Value);
}
