using Synap.Application.Features.Calendar;
using Synap.Domain;

namespace Synap.Application.Features.Planning;

/// <summary>Lo que comparten el plan del día y la búsqueda de un hueco: la zona, las horas y qué ocupa tiempo.</summary>
internal static class PlanClock
{
    /// <summary>La zona del navegador si es válida; si no, la guardada del usuario.</summary>
    public static string? Timezone(string? sent, string? stored)
        => sent is not null && TimeZoneInfo.TryFindSystemTimeZoneById(sent, out _) ? sent : stored;

    public static DateTime At(DateOnly day, TimeOnly time, string? timezone) => UserClock.ToUtc(day.ToDateTime(time), timezone);

    /// <summary>El rato que ocupa un hábito con hora ese día, siempre a su hora de reloj.</summary>
    public static BusyTime HabitTime(Habit habit, DateOnly day, string? timezone)
    {
        var start = day.ToDateTime(habit.StartTime!.Value);
        return new BusyTime(UserClock.ToUtc(start, timezone), UserClock.ToUtc(start.AddMinutes(habit.DurationMinutes!.Value), timezone));
    }

    /// <summary>
    /// Los eventos con hora, los hábitos con hora sin cumplir y la pausa de ese día. Los eventos de
    /// todo el día no ocupan tiempo.
    /// </summary>
    public static List<BusyTime> Busy(
        DateOnly day, TimeOnly? breakFrom, TimeOnly? breakTo, string? timezone, IEnumerable<CalendarEvent> events, IEnumerable<Habit> habits)
    {
        var busy = events.Where(e => !e.IsAllDay).Select(e => new BusyTime(e.StartUtc, e.EndUtc)).ToList();
        busy.AddRange(habits.Where(h => h.TakesTimeOn(day)).Select(h => HabitTime(h, day, timezone)));
        if (breakFrom is { } start && breakTo is { } end) busy.Add(new BusyTime(At(day, start, timezone), At(day, end, timezone)));
        return busy;
    }
}
