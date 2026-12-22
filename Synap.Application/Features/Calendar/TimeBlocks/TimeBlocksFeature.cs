using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Application.Features.Tasks;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Calendar.TimeBlocks;

/// <summary>Los bloques de una tarea sin terminar y los últimos ya pasados (specs/bloques-de-tiempo).</summary>
public sealed record ListTimeBlocksQuery(Guid TaskId) : IQuery<IReadOnlyList<TimeBlockDto>>
{
    public const int MaxPast = 5;
}

/// <summary><paramref name="BlockId"/> lo elige quien llama: repetirlo no crea otro bloque.</summary>
public sealed record ReserveTimeBlockCommand(Guid TaskId, Guid BlockId, Guid CalendarId, DateTime StartUtc, DateTime EndUtc) : ICommand<TimeBlockDto>;

public sealed record MoveTimeBlockCommand(Guid EventId, DateTime StartUtc, DateTime EndUtc) : ICommand<TimeBlockDto>;

public sealed record RemoveTimeBlockCommand(Guid EventId) : ICommand;

public sealed class ListTimeBlocksQueryHandler : IQueryHandler<ListTimeBlocksQuery, IReadOnlyList<TimeBlockDto>>
{
    private readonly ITimeBlockRepository _blocks;
    private readonly ICalendarStore _calendars;
    private readonly IUserContext _userContext;

    public ListTimeBlocksQueryHandler(ITimeBlockRepository blocks, ICalendarStore calendars, IUserContext userContext)
    {
        _blocks = blocks;
        _calendars = calendars;
        _userContext = userContext;
    }

    public async Task<Result<IReadOnlyList<TimeBlockDto>>> Handle(ListTimeBlocksQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        if (!(await _blocks.OwnedTasksDoneAsync(userId, [request.TaskId], cancellationToken)).ContainsKey(request.TaskId))
        {
            return Result.Failure<IReadOnlyList<TimeBlockDto>>(WorkTask.NotFound);
        }

        var now = DateTime.UtcNow;
        var calendars = (await _calendars.ListAsync(userId, cancellationToken)).ToDictionary(c => c.Id);
        var blocks = (await _blocks.ListByTaskAsync(userId, request.TaskId, cancellationToken))
            .Where(b => calendars.ContainsKey(b.CalendarId))
            .Select(b => TimeBlockDto.From(b, calendars[b.CalendarId], now))
            .ToList();

        // Sin fin es una repetición que sigue.
        var past = blocks.Where(b => b.EndUtc <= now).TakeLast(ListTimeBlocksQuery.MaxPast);
        return Result.Success<IReadOnlyList<TimeBlockDto>>([.. past, .. blocks.Where(b => !(b.EndUtc <= now))]);
    }
}

public sealed class TimeBlockCommandHandlers :
    ICommandHandler<ReserveTimeBlockCommand, TimeBlockDto>,
    ICommandHandler<MoveTimeBlockCommand, TimeBlockDto>,
    ICommandHandler<RemoveTimeBlockCommand>
{
    private readonly IWorkTaskWriteRepository _tasks;
    private readonly IAreaReadRepository _areas;
    private readonly ITimeBlockCalendar _calendar;
    private readonly IUserContext _userContext;

    public TimeBlockCommandHandlers(
        IWorkTaskWriteRepository tasks, IAreaReadRepository areas, ITimeBlockCalendar calendar, IUserContext userContext)
    {
        _tasks = tasks;
        _areas = areas;
        _calendar = calendar;
        _userContext = userContext;
    }

    public async Task<Result<TimeBlockDto>> Handle(ReserveTimeBlockCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        if (request.BlockId == Guid.Empty) return Result.Failure<TimeBlockDto>(TimeBlock.MissingId);

        var times = TimeBlock.CheckTimes(request.StartUtc, request.EndUtc, DateTime.UtcNow);
        if (times.IsFailure) return Result.Failure<TimeBlockDto>(times.Error);

        var task = await _tasks.GetOwnedAsync(request.TaskId, userId, cancellationToken);
        if (task is null) return Result.Failure<TimeBlockDto>(WorkTask.NotFound);
        if (task.Status == WorkTaskStatus.Done) return Result.Failure<TimeBlockDto>(TimeBlock.TaskDone);

        var area = await TaskAreas.WritableAsync(_areas, userId, task.AreaId.Value, TimeBlock.AreaArchived, cancellationToken);
        if (area.IsFailure) return Result.Failure<TimeBlockDto>(area.Error);

        return await _calendar.ReserveAsync(
            userId,
            new NewTimeBlock(request.TaskId, task.Title, request.BlockId, request.CalendarId, request.StartUtc, request.EndUtc),
            cancellationToken);
    }

    public async Task<Result<TimeBlockDto>> Handle(MoveTimeBlockCommand request, CancellationToken cancellationToken)
    {
        var times = TimeBlock.CheckTimes(request.StartUtc, request.EndUtc, DateTime.UtcNow);
        return times.IsFailure
            ? Result.Failure<TimeBlockDto>(times.Error)
            : await _calendar.MoveAsync(_userContext.RequireUserId(), request.EventId, request.StartUtc, request.EndUtc, cancellationToken);
    }

    public Task<Result> Handle(RemoveTimeBlockCommand request, CancellationToken cancellationToken)
        => _calendar.RemoveAsync(_userContext.RequireUserId(), request.EventId, cancellationToken);
}
