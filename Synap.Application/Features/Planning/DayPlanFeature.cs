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

/// <summary>Un hábito con hora que ocupa tiempo ese día.</summary>
public sealed record PlanHabitDto(Guid Id, string Name, string? Icon, string? Color, DateTime StartUtc, DateTime EndUtc);

/// <summary>
/// <paramref name="AlreadyReserved"/> cuenta las tareas que se quedan fuera por tener ya un bloque sin
/// terminar, ese día o cualquier otro antes de vencer. <paramref name="Calendar"/> es null sin calendario conectado.
/// </summary>
public sealed record DayPlanView(
    DateOnly Date,
    IReadOnlyList<PlanItemDto> Items,
    TodaySection<PlanUnplacedDto> Unplaced,
    int AlreadyReserved,
    IReadOnlyList<TodayEventDto> Events,
    TodayCalendarState? Calendar,
    IReadOnlyList<PlanHabitDto> Habits);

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
    private readonly IHabitWriteRepository _habits;

    public GetDayPlanQueryHandler(
        IUserContext userContext, IUserWriteRepository users, IAreaReadRepository areas, IWorkTaskReadRepository tasks, ICalendarReader calendar,
        IHabitWriteRepository habits)
    {
        _userContext = userContext;
        _users = users;
        _areas = areas;
        _tasks = tasks;
        _calendar = calendar;
        _habits = habits;
    }

    public async Task<Result<DayPlanView>> Handle(GetDayPlanQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var user = await _users.GetByIdAsync(userId, cancellationToken);
        if (user is null) return Result.Failure<DayPlanView>(Error.NotFound("Usuario no encontrado."));

        var nowUtc = DateTime.UtcNow;
        var timezone = PlanClock.Timezone(request.Timezone, user.Timezone);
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

        // Los bloques de otros días, hasta lo más tarde que puede vencer una candidata
        // (planificar-al-crear-tarea design.md D7). Solo dicen qué tareas ya tienen su rato.
        var upcoming = candidates.Any(c => c.Task.DueDate >= GetTodayQueryHandler.LocalDate(nowUtc, timezone))
            && await _calendar.ListEventsAsync(
                userId, nowUtc, At(day.AddDays(DayPlanner.DaysAhead + 1), TimeOnly.MinValue, timezone),
                GetDayPlanQuery.MaxEvents, areaId: null, cancellationToken) is CalendarReadResult.Ok(var later, _)
                ? later
                : [];

        // Los hábitos ocupan tiempo aunque se planifique un solo ámbito, como los eventos.
        var habits = await _habits.ListByUserAsync(userId, archived: false, cancellationToken);

        return Result.Success(Build(request, nowUtc, timezone, candidates, read, upcoming, habits));
    }

    internal static Error? Check(GetDayPlanQuery request, DateTime nowUtc, string? timezone)
    {
        if (request.Date is not { } day) return MissingData;
        if (CheckHours(request.From, request.To, request.BreakFrom, request.BreakTo) is { } error) return error;

        var today = GetTodayQueryHandler.LocalDate(nowUtc, timezone);
        return day == today || day == today.AddDays(1) ? null : BadDay;
    }

    /// <summary>Por qué no vale un horario con su pausa, o null.</summary>
    internal static Error? CheckHours(TimeOnly? from, TimeOnly? to, TimeOnly? breakFrom, TimeOnly? breakTo)
    {
        if (from is null || to is null) return MissingData;
        if (to <= from) return BadHours;
        if (breakFrom is null && breakTo is null) return null;
        return breakFrom is null || breakTo is null || breakTo <= breakFrom || breakFrom < from || breakTo > to ? BadBreak : null;
    }

    /// <summary>
    /// El plan con datos ya leídos y comprobados: los mismos datos dan siempre el mismo plan.
    /// <paramref name="upcoming"/> son los eventos de otros días, que no se devuelven.
    /// </summary>
    internal static DayPlanView Build(
        GetDayPlanQuery request, DateTime nowUtc, string? timezone, IReadOnlyList<PlanCandidate> candidates, CalendarReadResult read,
        IReadOnlyList<CalendarEvent>? upcoming = null, IReadOnlyList<Habit>? habits = null)
    {
        var day = request.Date!.Value;
        var (events, calendar) = read is CalendarReadResult.Ok(var all, var state)
            ? (all, new TodayCalendarState(state.LastSyncedAt, state.IsStale, state.NeedsReconnect))
            : ([], null);

        var reserved = events.Where(e => e.Block is not null && e.EndUtc > nowUtc).Select(e => e.Block!.TaskId).ToHashSet();
        var blocks = (upcoming ?? []).Where(e => e.Block is not null && e.EndUtc > nowUtc).ToLookup(e => e.Block!.TaskId, e => e.EndUtc);
        var pending = candidates.Where(c => !reserved.Contains(c.Task.Id) && !HasTimeBeforeDue(c.Task)).ToList();
        var busy = PlanClock.Busy(day, request.BreakFrom, request.BreakTo, timezone, events, habits ?? []);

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
            calendar,
            [.. (habits ?? []).Where(h => h.TakesTimeOn(day)).OrderBy(h => h.StartTime).Select(h =>
            {
                var time = PlanClock.HabitTime(h, day, timezone);
                return new PlanHabitDto(h.Id.Value, h.Name, h.Icon, h.Color, time.StartUtc, time.EndUtc);
            })]);

        // Un rato que acaba después de vencer no evita que la tarea sea urgente.
        bool HasTimeBeforeDue(TaskSummary task)
            => task.DueDate is { } due && blocks[task.Id].Any(end => end <= At(due.AddDays(1), TimeOnly.MinValue, timezone));
    }

    private static int Minutes(PlanCandidate candidate) => candidate.Task.EstimatedMinutes ?? DayPlanner.AssumedMinutes;

    private static DateTime At(DateOnly day, TimeOnly time, string? timezone) => PlanClock.At(day, time, timezone);
}
