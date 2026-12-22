namespace Synap.Domain;

/// <summary>Un rato ocupado, en UTC y sin incluir el final.</summary>
public readonly record struct BusyTime(DateTime StartUtc, DateTime EndUtc);

/// <summary>
/// Encaja tareas en los huecos de un día con reglas fijas (planificar-mi-dia design.md D1 y D2): cada
/// una, en el orden recibido, ocupa el primer hueco donde cabe entera. No conoce tareas, usuarios ni
/// calendarios, solo duraciones y ratos ocupados.
/// </summary>
public static class DayPlanner
{
    /// <summary>Cuántos días después del planificado puede vencer una tarea para entrar en el plan.</summary>
    public const int DaysAhead = 7;

    /// <summary>Lo que dura en el plan una tarea sin duración estimada.</summary>
    public const int AssumedMinutes = 60;

    private static readonly TimeSpan Step = TimeSpan.FromMinutes(15);

    /// <summary>
    /// El inicio de cada duración, en su mismo orden, o null si no cabe dentro de
    /// [<paramref name="fromUtc"/>, <paramref name="toUtc"/>). Que una no quepa no impide colocar las
    /// siguientes. Todos los inicios caen en un cuarto de hora en punto.
    /// </summary>
    public static IReadOnlyList<DateTime?> Place(
        DateTime fromUtc, DateTime toUtc, IEnumerable<BusyTime> busy, IReadOnlyList<TimeSpan> durations)
    {
        var taken = busy.Where(b => b.EndUtc > b.StartUtc).ToList();
        var starts = new DateTime?[durations.Count];

        for (var i = 0; i < durations.Count; i++)
        {
            var start = NextQuarter(fromUtc);
            foreach (var slot in taken.OrderBy(b => b.StartUtc))
            {
                if (start + durations[i] <= slot.StartUtc) break;
                if (slot.EndUtc > start) start = NextQuarter(slot.EndUtc);
            }

            if (start + durations[i] > toUtc) continue;

            starts[i] = start;
            taken.Add(new BusyTime(start, start + durations[i]));
        }

        return starts;
    }

    /// <summary>Todas las zonas horarias en uso van a cuartos de hora de UTC: vale también para la hora local.</summary>
    private static DateTime NextQuarter(DateTime moment)
    {
        var over = moment.Ticks % Step.Ticks;
        return over == 0 ? moment : moment.AddTicks(Step.Ticks - over);
    }
}
