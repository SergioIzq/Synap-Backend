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

    /// <summary>Los eventos con hora y la pausa de ese día. Los de todo el día no ocupan tiempo.</summary>
    public static List<BusyTime> Busy(DateOnly day, TimeOnly? breakFrom, TimeOnly? breakTo, string? timezone, IEnumerable<CalendarEvent> events)
    {
        var busy = events.Where(e => !e.IsAllDay).Select(e => new BusyTime(e.StartUtc, e.EndUtc)).ToList();
        if (breakFrom is { } start && breakTo is { } end) busy.Add(new BusyTime(At(day, start, timezone), At(day, end, timezone)));
        return busy;
    }
}
