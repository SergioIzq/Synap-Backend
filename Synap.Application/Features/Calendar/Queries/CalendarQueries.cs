using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Calendar.Queries;

// ---- Respuestas ----

/// <summary>
/// Resumen de un calendario copiado (design.md Decisión 6): preferencias y estado de sincronización.
/// <see cref="AreaId"/> es null cuando no tiene ámbito o el suyo está archivado (vista-hoy D5).
/// </summary>
public sealed record CalendarSummary(
    Guid Id,
    string Name,
    string EffectiveColor,
    string? Color,
    Guid? AreaId,
    bool Enabled,
    DateTime? LastSyncedAt,
    string? LastSyncError);

public sealed record CalendarListResponse(IReadOnlyList<CalendarSummary> Calendars);

/// <summary>Un evento en la respuesta de la API (design.md Decisión 6).</summary>
public sealed record CalendarEventDto(
    string Title,
    DateTime StartUtc,
    DateTime? EndUtc,
    bool IsAllDay,
    string? AllDayDate,
    bool IsRecurring,
    string? Location,
    string? Description,
    string? CalendarId,
    Guid? AreaId,
    string? AreaName,
    string Color,
    CalendarEventBlockDto? Block = null);

/// <summary>La tarea de un evento que es un bloque de tiempo, y si se puede mover desde Synap.</summary>
public sealed record CalendarEventBlockDto(Guid EventId, Guid TaskId, bool TaskDone, bool Movable);

public sealed record CalendarEventsResponse(
    IReadOnlyList<CalendarEventDto> Events,
    DateTime? LastSyncedAt,
    bool NeedsReconnect,
    bool SyncFailing);

// ---- GET /api/calendar/calendars ----

public sealed record GetCalendarsQuery : IQuery<CalendarListResponse>;

public sealed class GetCalendarsQueryHandler : IQueryHandler<GetCalendarsQuery, CalendarListResponse>
{
    private readonly ICalendarStore _store;
    private readonly IAreaReadRepository _areas;
    private readonly IUserContext _userContext;

    public GetCalendarsQueryHandler(ICalendarStore store, IAreaReadRepository areas, IUserContext userContext)
    {
        _store = store;
        _areas = areas;
        _userContext = userContext;
    }

    public async Task<Result<CalendarListResponse>> Handle(
        GetCalendarsQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var calendars = await _store.ListAsync(userId, cancellationToken);

        // El árbol solo trae elementos no archivados: un ámbito archivado cuenta como sin ámbito.
        var activeAreas = (await _areas.TreeAsync(userId, cancellationToken)).Select(a => a.Id).ToHashSet();

        var items = calendars.Select(c => new CalendarSummary(
            c.Id.Value,
            c.DisplayName,
            c.EffectiveColor,
            c.Color,
            c.AreaId is { } areaId && activeAreas.Contains(areaId.Value) ? areaId.Value : null,
            c.Enabled,
            c.LastSyncedAt,
            c.LastSyncError))
            .ToList();

        return Result.Success(new CalendarListResponse(items));
    }
}

// ---- GET /api/calendar/events ----

public sealed record GetCalendarEventsQuery(DateTime FromUtc, DateTime ToUtc, Guid? AreaId)
    : IQuery<CalendarEventsResponse>
{
    public const int MaxDays = 62;
    public const int MaxEvents = 500;
}

public sealed class GetCalendarEventsQueryHandler : IQueryHandler<GetCalendarEventsQuery, CalendarEventsResponse>
{
    private readonly ICalendarReader _reader;
    private readonly ITimeBlockRepository _blocks;
    private readonly IUserContext _userContext;

    public static readonly Error IntervalTooLong =
        Error.Validation($"El intervalo de fechas no puede superar los {GetCalendarEventsQuery.MaxDays} días.");

    public static readonly Error InvalidInterval =
        Error.Validation("El inicio tiene que ser anterior al fin.");

    public GetCalendarEventsQueryHandler(ICalendarReader reader, ITimeBlockRepository blocks, IUserContext userContext)
    {
        _reader = reader;
        _blocks = blocks;
        _userContext = userContext;
    }

    public async Task<Result<CalendarEventsResponse>> Handle(
        GetCalendarEventsQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();

        if (request.FromUtc >= request.ToUtc)
        {
            return Result.Failure<CalendarEventsResponse>(InvalidInterval);
        }

        if ((request.ToUtc - request.FromUtc).TotalDays > GetCalendarEventsQuery.MaxDays)
        {
            return Result.Failure<CalendarEventsResponse>(IntervalTooLong);
        }

        var read = await _reader.ListEventsAsync(
            userId, request.FromUtc, request.ToUtc, GetCalendarEventsQuery.MaxEvents, request.AreaId, cancellationToken);

        // Un evento solo es un bloque si su tarea existe y es del usuario (bloques-de-tiempo D1).
        var taskIds = read is CalendarReadResult.Ok ok
            ? ok.Events.Select(e => e.Block?.TaskId).OfType<Guid>().Distinct().ToList()
            : [];
        var tasksDone = taskIds.Count == 0
            ? new Dictionary<Guid, bool>()
            : await _blocks.OwnedTasksDoneAsync(userId, taskIds, cancellationToken);

        return read switch
        {
            CalendarReadResult.NotConnected =>
                Result.Success(new CalendarEventsResponse([], null, false, false)),
            CalendarReadResult.Ok(var events, var state) =>
                Result.Success(new CalendarEventsResponse(
                    events.Select(e => ToDto(e, tasksDone, DateTime.UtcNow)).ToList(),
                    state.LastSyncedAt,
                    state.NeedsReconnect,
                    state.SyncFailing)),
            _ => Result.Success(new CalendarEventsResponse([], null, false, false)),
        };
    }

    private static CalendarEventDto ToDto(CalendarEvent e, IReadOnlyDictionary<Guid, bool> tasksDone, DateTime nowUtc) => new(
        e.Title,
        e.StartUtc,
        e.IsAllDay ? null : e.EndUtc,
        e.IsAllDay,
        e.AllDayDate?.ToString("yyyy-MM-dd"),
        e.IsRecurring,
        e.Location,
        e.Description,
        e.Calendar?.CalendarId.ToString(),
        e.Area?.Id,
        e.Area?.Name,
        e.Calendar?.Color ?? "#3b82f6",
        e.Block is { } block && tasksDone.TryGetValue(block.TaskId, out var done)
            ? new CalendarEventBlockDto(block.EventId, block.TaskId, done, TimeBlock.IsMovable(e.IsRecurring, e.IsAllDay, e.EndUtc, nowUtc))
            : null);
}
