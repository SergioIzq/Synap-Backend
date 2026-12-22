using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Application.Features.Calendar;
using Synap.Application.Features.Today;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Planning;

/// <summary>
/// La propuesta de plan para hoy o mañana (specs/planificacion-del-dia). Las horas son del reloj del
/// usuario. Solo lee: el tiempo se reserva después, tarea a tarea, con la API de bloques
/// (planificar-mi-dia design.md D5). <paramref name="Timezone"/> es la del navegador; sin ella vale la
/// guardada, que solo tiene quien ya ha usado el asistente o los recordatorios.
/// </summary>
public sealed record GetDayPlanQuery(
    DateOnly? Date, TimeOnly? From, TimeOnly? To, TimeOnly? BreakFrom = null, TimeOnly? BreakTo = null, Guid? AreaId = null, string? Timezone = null)
    : IQuery<DayPlanView>
{
    /// <summary>Muy por encima de los de «Hoy»: un evento omitido haría proponer una hora ocupada.</summary>
    public const int MaxEvents = 500;
}

/// <summary>Una tarea colocada. <paramref name="DurationAssumed"/> dice que no tenía duración estimada.</summary>
public sealed record PlanItemDto(TodayTaskDto Task, DateTime StartUtc, DateTime EndUtc, int Minutes, bool DurationAssumed);

/// <summary>Una candidata que no cabe entera en ningún hueco.</summary>
public sealed record PlanUnplacedDto(TodayTaskDto Task, int Minutes, bool DurationAssumed);

/// <summary>
/// <paramref name="AlreadyReserved"/> cuenta las tareas que se quedan fuera por tener ya un bloque sin
/// terminar ese día. <paramref name="Calendar"/> es null sin calendario conectado.
/// </summary>
public sealed record DayPlanView(
    DateOnly Date,
    IReadOnlyList<PlanItemDto> Items,
    TodaySection<PlanUnplacedDto> Unplaced,
    int AlreadyReserved,
    IReadOnlyList<TodayEventDto> Events,
    TodayCalendarState? Calendar);

public sealed class GetDayPlanQueryHandler : IQueryHandler<GetDayPlanQuery, DayPlanView>
{
    public static readonly Error MissingData = Error.Validation("Indica el día y el horario del plan.");
    public static readonly Error BadHours = Error.Validation("El horario tiene que terminar después de empezar.");
    public static readonly Error BadBreak = Error.Validation("La pausa tiene que quedar dentro del horario y terminar después de empezar.");
    public static readonly Error BadDay = Error.Validation("Solo puedes planificar hoy o mañana.");

    private readonly IUserContext _userContext;
    private readonly IUserWriteRepository _users;
    private readonly IAreaReadRepository _areas;
    private readonly IWorkTaskReadRepository _tasks;
    private readonly ICalendarReader _calendar;

    public GetDayPlanQueryHandler(
        IUserContext userContext, IUserWriteRepository users, IAreaReadRepository areas, IWorkTaskReadRepository tasks, ICalendarReader calendar)
    {
        _userContext = userContext;
        _users = users;
        _areas = areas;
        _tasks = tasks;
        _calendar = calendar;
    }

    public async Task<Result<DayPlanView>> Handle(GetDayPlanQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var user = await _users.GetByIdAsync(userId, cancellationToken);
        if (user is null) return Result.Failure<DayPlanView>(Error.NotFound("Usuario no encontrado."));

        var nowUtc = DateTime.UtcNow;
        var timezone = request.Timezone is { } sent && TimeZoneInfo.TryFindSystemTimeZoneById(sent, out _) ? sent : user.Timezone;
        if (Check(request, nowUtc, timezone) is { } error) return Result.Failure<DayPlanView>(error);

        // Un ámbito ajeno, archivado o que no es raíz es uno que no existe.
        if (request.AreaId is { } areaId
            && !(await _areas.TreeAsync(userId, cancellationToken)).Any(a => a.Id == areaId && a.ParentId is null))
        {
            return Result.Failure<DayPlanView>(Area.NotFound);
        }

        var day = request.Date!.Value;
        var candidates = await _tasks.ListForPlanAsync(userId, day, request.AreaId, cancellationToken);

        // Los eventos de todos los ámbitos ocupan tiempo, aunque se planifique solo uno.
        var read = await _calendar.ListEventsAsync(
            userId, At(day, TimeOnly.MinValue, timezone), At(day.AddDays(1), TimeOnly.MinValue, timezone),
            GetDayPlanQuery.MaxEvents, areaId: null, cancellationToken);

        return Result.Success(Build(request, nowUtc, timezone, candidates, read));
    }

    internal static Error? Check(GetDayPlanQuery request, DateTime nowUtc, string? timezone)
    {
        if (request.Date is not { } day || request.From is not { } from || request.To is not { } to) return MissingData;
        if (to <= from) return BadHours;
        if (request.BreakFrom is not null || request.BreakTo is not null)
        {
            if (request.BreakFrom is not { } breakFrom || request.BreakTo is not { } breakTo) return BadBreak;
            if (breakTo <= breakFrom || breakFrom < from || breakTo > to) return BadBreak;
        }

        var today = GetTodayQueryHandler.LocalDate(nowUtc, timezone);
        return day == today || day == today.AddDays(1) ? null : BadDay;
    }

    /// <summary>El plan con datos ya leídos y comprobados: los mismos datos dan siempre el mismo plan.</summary>
    internal static DayPlanView Build(
        GetDayPlanQuery request, DateTime nowUtc, string? timezone, IReadOnlyList<PlanCandidate> candidates, CalendarReadResult read)
    {
        var day = request.Date!.Value;
        var (events, calendar) = read is CalendarReadResult.Ok(var all, var state)
            ? (all, new TodayCalendarState(state.LastSyncedAt, state.IsStale, state.NeedsReconnect))
            : ([], null);

        var reserved = events.Where(e => e.Block is not null && e.EndUtc > nowUtc).Select(e => e.Block!.TaskId).ToHashSet();
        var pending = candidates.Where(c => !reserved.Contains(c.Task.Id)).ToList();

        var busy = events.Where(e => !e.IsAllDay).Select(e => new BusyTime(e.StartUtc, e.EndUtc)).ToList();
        if (request is { BreakFrom: { } breakFrom, BreakTo: { } breakTo })
        {
            busy.Add(new BusyTime(At(day, breakFrom, timezone), At(day, breakTo, timezone)));
        }

        var fromUtc = At(day, request.From!.Value, timezone);
        var starts = DayPlanner.Place(
            nowUtc > fromUtc ? nowUtc : fromUtc,
            At(day, request.To!.Value, timezone),
            busy,
            [.. pending.Select(c => TimeSpan.FromMinutes(Minutes(c)))]);

        var items = new List<PlanItemDto>();
        var unplaced = new List<PlanUnplacedDto>();
        foreach (var (candidate, start) in pending.Zip(starts))
        {
            var task = TodayTaskDto.From(candidate.Task, candidate.RootAreaId, candidate.RootAreaName);
            var minutes = Minutes(candidate);
            var assumed = candidate.Task.EstimatedMinutes is null;
            if (start is { } startUtc) items.Add(new PlanItemDto(task, startUtc, startUtc.AddMinutes(minutes), minutes, assumed));
            else unplaced.Add(new PlanUnplacedDto(task, minutes, assumed));
        }

        return new DayPlanView(
            day,
            [.. items.OrderBy(i => i.StartUtc)],
            TodaySection<PlanUnplacedDto>.Of(unplaced),
            candidates.Count - pending.Count,
            [.. events.OrderBy(e => e.IsAllDay ? 0 : 1).ThenBy(e => e.StartUtc).Select(TodayEventDto.From)],
            calendar);
    }

    private static int Minutes(PlanCandidate candidate) => candidate.Task.EstimatedMinutes ?? DayPlanner.AssumedMinutes;

    private static DateTime At(DateOnly day, TimeOnly time, string? timezone) => UserClock.ToUtc(day.ToDateTime(time), timezone);
}
