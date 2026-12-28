using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Application.Features.Calendar;
using Synap.Application.Features.Today;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Planning;

/// <summary>
/// El primer rato libre donde cabe una duración (specs/planificacion-del-dia «Buscar el primer hueco
/// para una duración»). No necesita la tarea y solo lee. <paramref name="After"/> es el momento desde
/// el que se busca, ahora si falta o ya ha pasado; <paramref name="IgnoreEventId"/>, el bloque que se
/// está moviendo, que no cuenta como ocupado.
/// </summary>
public sealed record GetFirstSlotQuery(
    int? Minutes,
    TimeOnly? From,
    TimeOnly? To,
    TimeOnly? BreakFrom = null,
    TimeOnly? BreakTo = null,
    bool Weekends = false,
    DateOnly? DueDate = null,
    DateTime? After = null,
    Guid? IgnoreEventId = null,
    string? Timezone = null) : IQuery<FirstSlotView>
{
    /// <summary>Hasta cuántos días después de hoy se busca.</summary>
    public const int MaxDaysAhead = 60;

    /// <summary>Días de eventos que se leen de una vez: la mayoría de las búsquedas acaban en la primera.</summary>
    public const int DaysPerRead = 7;
}

public sealed record SlotDto(DateTime StartUtc, DateTime EndUtc, bool AfterDueDate);

/// <summary>
/// <paramref name="Slot"/> es null si no hay ninguno en los próximos días, y
/// <paramref name="Calendar"/>, sin calendario conectado.
/// </summary>
public sealed record FirstSlotView(SlotDto? Slot, TodayCalendarState? Calendar);

public sealed class GetFirstSlotQueryHandler : IQueryHandler<GetFirstSlotQuery, FirstSlotView>
{
    private readonly IUserContext _userContext;
    private readonly IUserWriteRepository _users;
    private readonly ICalendarReader _calendar;
    private readonly IHabitWriteRepository _habits;

    public GetFirstSlotQueryHandler(IUserContext userContext, IUserWriteRepository users, ICalendarReader calendar, IHabitWriteRepository habits)
    {
        _userContext = userContext;
        _users = users;
        _calendar = calendar;
        _habits = habits;
    }

    public async Task<Result<FirstSlotView>> Handle(GetFirstSlotQuery request, CancellationToken cancellationToken)
    {
        if (Check(request) is { } error) return Result.Failure<FirstSlotView>(error);

        var userId = _userContext.RequireUserId();
        var user = await _users.GetByIdAsync(userId, cancellationToken);
        if (user is null) return Result.Failure<FirstSlotView>(Error.NotFound("Usuario no encontrado."));

        var timezone = PlanClock.Timezone(request.Timezone, user.Timezone);
        var habits = await _habits.ListByUserAsync(userId, archived: false, cancellationToken);
        return Result.Success(await FindAsync(_calendar, userId, habits, request, DateTime.UtcNow, timezone, cancellationToken));
    }

    internal static Error? Check(GetFirstSlotQuery request)
    {
        if (request.Minutes is not { } minutes
            || minutes < TimeBlock.MinDuration.TotalMinutes
            || minutes > TimeBlock.MaxDuration.TotalMinutes)
        {
            return TimeBlock.BadDuration;
        }

        return GetDayPlanQueryHandler.CheckHours(request.From, request.To, request.BreakFrom, request.BreakTo);
    }

    /// <summary>La búsqueda con una consulta ya comprobada: día a día, hasta el primero con sitio.</summary>
    internal static async Task<FirstSlotView> FindAsync(
        ICalendarReader calendar, Guid userId, IReadOnlyList<Habit> habits, GetFirstSlotQuery request, DateTime nowUtc, string? timezone,
        CancellationToken cancellationToken)
    {
        var sinceUtc = request.After is { } after && after > nowUtc ? after : nowUtc;
        var last = GetTodayQueryHandler.LocalDate(nowUtc, timezone).AddDays(GetFirstSlotQuery.MaxDaysAhead);

        TodayCalendarState? state = null;
        for (var first = GetTodayQueryHandler.LocalDate(sinceUtc, timezone); first <= last; first = first.AddDays(GetFirstSlotQuery.DaysPerRead))
        {
            var end = first.AddDays(GetFirstSlotQuery.DaysPerRead - 1);
            var days = Days(first, end < last ? end : last);

            var (events, read) = await ReadAsync(days);
            state ??= read;

            // Con el tope alcanzado faltan los últimos eventos: se lee cada día por separado.
            var truncated = events.Count >= GetDayPlanQuery.MaxEvents;
            foreach (var day in days.Where(d => request.Weekends || d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)))
            {
                var dayEvents = truncated ? (await ReadAsync([day])).Events : events;
                if (Place(request, day, sinceUtc, timezone, dayEvents, habits) is { } slot) return new FirstSlotView(slot, state);
            }
        }

        return new FirstSlotView(null, state);

        async Task<(IReadOnlyList<CalendarEvent> Events, TodayCalendarState? State)> ReadAsync(IReadOnlyList<DateOnly> days)
        {
            var result = await calendar.ListEventsAsync(
                userId, PlanClock.At(days[0], TimeOnly.MinValue, timezone), PlanClock.At(days[^1].AddDays(1), TimeOnly.MinValue, timezone),
                GetDayPlanQuery.MaxEvents, areaId: null, cancellationToken);
            return result is CalendarReadResult.Ok(var events, var copy)
                ? (events, new TodayCalendarState(copy.LastSyncedAt, copy.IsStale, copy.NeedsReconnect))
                : ([], null);
        }
    }

    private static SlotDto? Place(
        GetFirstSlotQuery request, DateOnly day, DateTime sinceUtc, string? timezone, IReadOnlyList<CalendarEvent> events, IReadOnlyList<Habit> habits)
    {
        var fromUtc = PlanClock.At(day, request.From!.Value, timezone);
        var duration = TimeSpan.FromMinutes(request.Minutes!.Value);
        var start = DayPlanner.Place(
            sinceUtc > fromUtc ? sinceUtc : fromUtc,
            PlanClock.At(day, request.To!.Value, timezone),
            PlanClock.Busy(
                day, request.BreakFrom, request.BreakTo, timezone,
                events.Where(e => request.IgnoreEventId is null || e.Block?.EventId != request.IgnoreEventId),
                habits),
            [duration])[0];

        return start is { } startUtc ? new SlotDto(startUtc, startUtc + duration, day > request.DueDate) : null;
    }

    private static List<DateOnly> Days(DateOnly first, DateOnly last)
        => [.. Enumerable.Range(0, last.DayNumber - first.DayNumber + 1).Select(first.AddDays)];
}
