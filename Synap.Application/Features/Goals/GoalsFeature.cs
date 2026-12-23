using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Application.Features.Kash;
using Synap.Application.Features.Tasks;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Goals;

/// <summary>Una tarea vinculada, con el elemento al que pertenece ahora.</summary>
public sealed record GoalTaskDto(Guid Id, string Title, string Status, Guid AreaId, string AreaName);

/// <summary>Un objetivo tal como lo ve la web, con su progreso ya calculado (objetivos-en-ambitos design.md D4).</summary>
public sealed record GoalDto(
    Guid Id,
    string Title,
    string? Description,
    DateOnly? TargetDate,
    string Measure,
    decimal? StartValue,
    decimal? CurrentValue,
    decimal? TargetValue,
    string? Unit,
    int Progress,
    int TasksDone,
    int TasksTotal,
    IReadOnlyList<GoalTaskDto> Tasks,
    DateTime? AchievedAt,
    Guid? KashGoalId,
    DateTime? KashSyncedAt)
{
    public static GoalDto From(Goal goal, IReadOnlyDictionary<Guid, GoalTaskInfo> tasksById)
    {
        var tasks = goal.Tasks
            .Select(t => tasksById.GetValueOrDefault(t.TaskId.Value))
            .OfType<GoalTaskInfo>()
            .OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var done = tasks.Count(t => t.Status == WorkTaskStatus.Done);

        return new GoalDto(
            goal.Id.Value,
            goal.Title,
            goal.Description,
            goal.TargetDate,
            GoalWire.ToWire(goal.Measure),
            goal.StartValue,
            goal.CurrentValue,
            goal.TargetValue,
            goal.Unit,
            goal.Measure == GoalMeasure.Tasks
                ? GoalProgress.FromTasks(done, tasks.Count)
                : GoalProgress.FromValue(goal.StartValue!.Value, goal.CurrentValue!.Value, goal.TargetValue!.Value),
            done,
            tasks.Count,
            [.. tasks.Select(t => new GoalTaskDto(t.Id, t.Title, WorkTaskWire.ToWire(t.Status), t.AreaId, t.AreaName))],
            Utc(goal.AchievedAt),
            goal.KashGoalId,
            Utc(goal.KashSyncedAt));
    }

    private static DateTime? Utc(DateTime? value) => value is { } date ? DateTime.SpecifyKind(date, DateTimeKind.Utc) : null;
}

/// <summary>
/// Los campos editables. <see cref="TaskIds"/> es el conjunto entero de tareas vinculadas; null no lo
/// cambia. Así el objetivo y sus tareas se guardan juntos o no se guarda nada. Con
/// <see cref="KashGoalId"/> queda vinculado a ese ahorro, y el inicial, la meta y la unidad se
/// ignoran porque los pone Kash; null no cambia el vínculo.
/// </summary>
public sealed record GoalInput(
    string? Title,
    string? Description = null,
    DateOnly? TargetDate = null,
    decimal? StartValue = null,
    decimal? TargetValue = null,
    string? Unit = null,
    IReadOnlyList<Guid>? TaskIds = null,
    Guid? KashGoalId = null);

// ---- Consulta (specs/objetivos «Consultar los objetivos de un elemento») ----

public sealed record ListAreaGoalsQuery(Guid AreaId) : IQuery<IReadOnlyList<GoalDto>>;

public sealed class ListAreaGoalsQueryHandler : IQueryHandler<ListAreaGoalsQuery, IReadOnlyList<GoalDto>>
{
    private readonly IGoalRepository _goals;
    private readonly IAreaReadRepository _areas;
    private readonly IUserContext _userContext;

    public ListAreaGoalsQueryHandler(IGoalRepository goals, IAreaReadRepository areas, IUserContext userContext)
    {
        _goals = goals;
        _areas = areas;
        _userContext = userContext;
    }

    public async Task<Result<IReadOnlyList<GoalDto>>> Handle(ListAreaGoalsQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        if (await _areas.LineageAsync(userId, request.AreaId, cancellationToken) is null)
        {
            return Result.Failure<IReadOnlyList<GoalDto>>(Area.NotFound);
        }

        var goals = await _goals.ListByAreaAsync(request.AreaId, cancellationToken);
        var taskIds = goals.SelectMany(g => g.Tasks).Select(t => t.TaskId.Value).Distinct().ToList();
        var tasks = (await _goals.OwnedTasksAsync(userId, taskIds, cancellationToken)).ToDictionary(t => t.Id);

        return Result.Success<IReadOnlyList<GoalDto>>(
        [
            .. goals
                .OrderBy(g => g.AchievedAt is not null)
                .ThenByDescending(g => g.AchievedAt)
                .ThenBy(g => g.TargetDate ?? DateOnly.MaxValue)
                .ThenBy(g => g.FechaCreacion)
                .Select(g => GoalDto.From(g, tasks)),
        ]);
    }
}

// ---- Comandos (specs/objetivos «Un objetivo pertenece a un elemento», «Conseguir, editar y borrar») ----

public sealed record CreateGoalCommand(Guid AreaId, string? Measure, GoalInput Input) : ICommand<Guid>;

public sealed record UpdateGoalCommand(Guid GoalId, GoalInput Input) : ICommand;

/// <summary>Solo el valor actual, sin enviar el resto.</summary>
public sealed record SetGoalValueCommand(Guid GoalId, decimal? Value) : ICommand;

/// <summary>Conseguido (<paramref name="Achieved"/> true) o reabierto; idempotente.</summary>
public sealed record SetGoalAchievedCommand(Guid GoalId, bool Achieved) : ICommand;

/// <summary>Deja de seguir su ahorro de Kash y conserva los últimos valores; idempotente.</summary>
public sealed record UnlinkKashGoalCommand(Guid GoalId) : ICommand;

/// <summary>Sus tareas se conservan.</summary>
public sealed record DeleteGoalCommand(Guid GoalId) : ICommand;

public sealed class GoalCommandHandlers :
    ICommandHandler<CreateGoalCommand, Guid>,
    ICommandHandler<UpdateGoalCommand>,
    ICommandHandler<SetGoalValueCommand>,
    ICommandHandler<SetGoalAchievedCommand>,
    ICommandHandler<UnlinkKashGoalCommand>,
    ICommandHandler<DeleteGoalCommand>
{
    private readonly IGoalRepository _goals;
    private readonly IAreaReadRepository _areas;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;
    private readonly KashGoalsReader _kash;

    public GoalCommandHandlers(
        IGoalRepository goals, IAreaReadRepository areas, KashGoalsReader kash, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _goals = goals;
        _areas = areas;
        _kash = kash;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<Guid>> Handle(CreateGoalCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var area = await TaskAreas.WritableAsync(_areas, userId, request.AreaId, Area.ArchivedParent, cancellationToken);
        if (area.IsFailure) return Result.Failure<Guid>(area.Error);

        if (await _goals.CountByAreaAsync(request.AreaId, cancellationToken) >= Goal.MaxPerArea)
        {
            return Result.Failure<Guid>(Goal.TooMany);
        }

        // Desde Kash, los valores son provisionales: LinkKashAsync pone los del ahorro antes de guardar.
        var input = request.Input.KashGoalId is null
            ? request.Input
            : request.Input with { StartValue = 0m, TargetValue = 1m, Unit = null };
        var created = Goal.Create(
            area.Value, request.Measure, input.Title, input.Description, input.TargetDate, input.StartValue, input.TargetValue, input.Unit);
        if (created.IsFailure) return Result.Failure<Guid>(created.Error);

        var goal = created.Value;
        var fromKash = await LinkKashAsync(goal, input.KashGoalId, userId, cancellationToken);
        if (fromKash.IsFailure) return Result.Failure<Guid>(fromKash.Error);

        var linked = await SetTasksAsync(goal, input.TaskIds, userId, cancellationToken);
        if (linked.IsFailure) return Result.Failure<Guid>(linked.Error);

        await _goals.CreateAsync(goal, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(goal.Id.Value);
    }

    public Task<Result> Handle(UpdateGoalCommand request, CancellationToken cancellationToken)
        => ChangeAsync(request.GoalId, async (goal, userId) =>
        {
            // Al vincular, los valores los pone Kash: de la edición solo cuentan los demás campos.
            var input = request.Input.KashGoalId is null
                ? request.Input
                : request.Input with { StartValue = goal.StartValue, TargetValue = goal.TargetValue, Unit = goal.Unit };
            var edited = goal.Edit(input.Title, input.Description, input.TargetDate, input.StartValue, input.TargetValue, input.Unit);
            if (edited.IsFailure) return edited;

            var fromKash = await LinkKashAsync(goal, input.KashGoalId, userId, cancellationToken);
            return fromKash.IsFailure ? fromKash : await SetTasksAsync(goal, input.TaskIds, userId, cancellationToken);
        }, cancellationToken);

    public Task<Result> Handle(SetGoalValueCommand request, CancellationToken cancellationToken)
        => ChangeAsync(request.GoalId, (goal, _) => Task.FromResult(goal.SetValue(request.Value)), cancellationToken);

    public Task<Result> Handle(SetGoalAchievedCommand request, CancellationToken cancellationToken)
        => ChangeAsync(request.GoalId, (goal, _) =>
        {
            if (request.Achieved) goal.Achieve(DateTime.UtcNow);
            else goal.Reopen();
            return Task.FromResult(Result.Success());
        }, cancellationToken);

    public Task<Result> Handle(UnlinkKashGoalCommand request, CancellationToken cancellationToken)
        => ChangeAsync(request.GoalId, (goal, _) =>
        {
            goal.UnlinkKash();
            return Task.FromResult(Result.Success());
        }, cancellationToken);

    public Task<Result> Handle(DeleteGoalCommand request, CancellationToken cancellationToken)
        => ChangeAsync(request.GoalId, (goal, _) =>
        {
            _goals.Delete(goal);
            return Task.FromResult(Result.Success());
        }, cancellationToken);

    private async Task<Result> LinkKashAsync(Goal goal, Guid? kashGoalId, Guid userId, CancellationToken cancellationToken)
    {
        if (kashGoalId is not { } id) return Result.Success();
        // Antes de llamar a Kash para nada.
        if (goal.Measure != GoalMeasure.Value) return Result.Failure(Goal.NotByValue);

        var found = await _kash.FindGoalAsync(userId, id, cancellationToken);
        return found.IsFailure
            ? Result.Failure(found.Error)
            : goal.LinkKash(id, found.Value.ImporteAhorrado, found.Value.ImporteObjetivo, DateTime.UtcNow);
    }

    /// <summary>
    /// Solo se comprueban las tareas que se añaden: una ya vinculada que se movió a otro sitio sigue
    /// valiendo. Ajena, inexistente o de otro elemento dan el mismo error (design.md D3).
    /// </summary>
    private async Task<Result> SetTasksAsync(Goal goal, IReadOnlyList<Guid>? taskIds, Guid userId, CancellationToken cancellationToken)
    {
        if (taskIds is null) return Result.Success();

        // Primero la medida y el límite, que no necesitan consultar nada.
        var before = goal.Tasks.Select(t => t.TaskId.Value).ToHashSet();
        var set = goal.SetTasks(taskIds);
        if (set.IsFailure) return set;

        var added = goal.Tasks.Select(t => t.TaskId.Value).Where(id => !before.Contains(id)).ToList();
        var owned = await _goals.OwnedTasksAsync(userId, added, cancellationToken);
        if (owned.Count != added.Count) return Result.Failure(Goal.InvalidTasks);

        // ponytail: una consulta por elemento distinto; si llegan a ser muchos, una sola CTE con todos.
        foreach (var areaId in owned.Select(t => t.AreaId).Distinct())
        {
            if (!await _areas.IsInSubtreeAsync(goal.AreaId.Value, areaId, cancellationToken))
            {
                return Result.Failure(Goal.InvalidTasks);
            }
        }

        return Result.Success();
    }

    /// <summary>Carga el objetivo del usuario (ajeno = inexistente), aplica el cambio y guarda solo si vale.</summary>
    private async Task<Result> ChangeAsync(Guid goalId, Func<Goal, Guid, Task<Result>> change, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var goal = await _goals.GetOwnedAsync(goalId, userId, cancellationToken);
        if (goal is null) return Result.Failure(Goal.NotFound);

        var changed = await change(goal, userId);
        if (changed.IsFailure) return changed;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
