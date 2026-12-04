using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Tasks;

/// <summary>El detalle de una tarea con su checklist y la ruta de su elemento.</summary>
public sealed record GetTaskQuery(Guid TaskId) : IQuery<TaskDetail>;

public sealed class GetTaskQueryHandler : IQueryHandler<GetTaskQuery, TaskDetail>
{
    private readonly IWorkTaskWriteRepository _taskWriteRepository;
    private readonly IAreaReadRepository _areaReadRepository;
    private readonly IUserContext _userContext;

    public GetTaskQueryHandler(IWorkTaskWriteRepository taskWriteRepository, IAreaReadRepository areaReadRepository, IUserContext userContext)
    {
        _taskWriteRepository = taskWriteRepository;
        _areaReadRepository = areaReadRepository;
        _userContext = userContext;
    }

    public async Task<Result<TaskDetail>> Handle(GetTaskQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var task = await _taskWriteRepository.GetOwnedAsync(request.TaskId, userId, cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskDetail>(WorkTask.NotFound);
        }

        var lineage = await _areaReadRepository.LineageAsync(userId, task.AreaId.Value, cancellationToken);
        return Result.Success(TaskDetail.From(task, lineage?.Path ?? []));
    }
}

/// <summary>Las tareas de un elemento y, si se pide, las de sus descendientes no archivados.</summary>
public sealed record ListAreaTasksQuery(Guid AreaId, bool IncludeDescendants = false) : IQuery<IReadOnlyList<TaskSummary>>;

public sealed class ListAreaTasksQueryHandler : IQueryHandler<ListAreaTasksQuery, IReadOnlyList<TaskSummary>>
{
    private readonly IWorkTaskReadRepository _taskReadRepository;
    private readonly IAreaReadRepository _areaReadRepository;
    private readonly IUserContext _userContext;

    public ListAreaTasksQueryHandler(IWorkTaskReadRepository taskReadRepository, IAreaReadRepository areaReadRepository, IUserContext userContext)
    {
        _taskReadRepository = taskReadRepository;
        _areaReadRepository = areaReadRepository;
        _userContext = userContext;
    }

    public async Task<Result<IReadOnlyList<TaskSummary>>> Handle(ListAreaTasksQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        if (await _areaReadRepository.LineageAsync(userId, request.AreaId, cancellationToken) is null)
        {
            return Result.Failure<IReadOnlyList<TaskSummary>>(Area.NotFound);
        }

        return Result.Success(await _taskReadRepository.ListByAreaAsync(userId, request.AreaId, request.IncludeDescendants, cancellationToken));
    }
}

/// <summary>
/// Las tareas con fecha límite en un intervalo, para la vista Calendario (ambitos-y-tareas design.md
/// D9). Como mucho 62 días, el mismo límite que los eventos.
/// </summary>
public sealed record ListTasksByDueQuery(DateOnly From, DateOnly To) : IQuery<IReadOnlyList<TaskSummary>>
{
    public const int MaxDays = 62;
}

public sealed class ListTasksByDueQueryHandler : IQueryHandler<ListTasksByDueQuery, IReadOnlyList<TaskSummary>>
{
    public static readonly Error InvalidRange = Error.Validation("El final del intervalo no puede ser anterior al principio.");
    public static readonly Error RangeTooLong = Error.Validation($"El intervalo no puede superar los {ListTasksByDueQuery.MaxDays} días.");

    private readonly IWorkTaskReadRepository _taskReadRepository;
    private readonly IUserContext _userContext;

    public ListTasksByDueQueryHandler(IWorkTaskReadRepository taskReadRepository, IUserContext userContext)
    {
        _taskReadRepository = taskReadRepository;
        _userContext = userContext;
    }

    public async Task<Result<IReadOnlyList<TaskSummary>>> Handle(ListTasksByDueQuery request, CancellationToken cancellationToken)
    {
        if (request.To < request.From)
        {
            return Result.Failure<IReadOnlyList<TaskSummary>>(InvalidRange);
        }

        if (request.To.DayNumber - request.From.DayNumber > ListTasksByDueQuery.MaxDays)
        {
            return Result.Failure<IReadOnlyList<TaskSummary>>(RangeTooLong);
        }

        return Result.Success(await _taskReadRepository.ListByDueRangeAsync(
            _userContext.RequireUserId(), request.From, request.To, cancellationToken));
    }
}
