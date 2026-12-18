namespace Synap.Domain;

/// <summary>Racha actual, mejor racha y porcentaje de 30 días; <see cref="CompletionRate"/> es null sin días transcurridos.</summary>
public sealed record HabitStats(int CurrentStreak, int BestStreak, int? CompletionRate)
{
    public const int RateWindowDays = 30;

    /// <summary>
    /// specs/habitos «Rachas y porcentaje de cumplimiento», calculado al leer (habitos design.md D2).
    /// Solo cuentan los días programados desde <paramref name="createdOn"/>; hoy cuenta si está
    /// marcado y, si no, ni rompe la racha ni entra en el porcentaje.
    /// </summary>
    public static HabitStats Compute(int daysOfWeek, DateOnly createdOn, IEnumerable<DateOnly> checks, DateOnly today)
    {
        var done = checks.ToHashSet();
        bool Counts(DateOnly day) => Habit.IsScheduled(daysOfWeek, day) && (day < today || done.Contains(day));

        int best = 0, run = 0;
        int rateDone = 0, rateTotal = 0;
        var rateFrom = today.AddDays(-(RateWindowDays - 1));

        for (var day = createdOn; day <= today; day = day.AddDays(1))
        {
            if (!Counts(day)) continue;

            var hit = done.Contains(day);
            run = hit ? run + 1 : 0;
            best = Math.Max(best, run);

            if (day >= rateFrom)
            {
                rateTotal++;
                if (hit) rateDone++;
            }
        }

        int? rate = rateTotal == 0 ? null : (int)Math.Round(100.0 * rateDone / rateTotal, MidpointRounding.AwayFromZero);
        // La racha que sigue viva al llegar a hoy es la actual: un fallo la habría puesto a cero.
        return new HabitStats(run, best, rate);
    }
}
