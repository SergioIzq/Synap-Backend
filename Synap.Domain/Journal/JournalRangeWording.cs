using System.Globalization;
using System.Text.RegularExpressions;

namespace Synap.Domain;

/// <summary>Días locales completos, los dos incluidos.</summary>
public sealed record JournalRange(DateOnly First, DateOnly Last);

/// <summary>
/// Convierte el periodo tal como lo dice el usuario («ayer», «la semana pasada», «noviembre») en
/// días, mirando hacia atrás: aquí «el viernes» es el último que ya pasó, y en
/// <see cref="CalendarRangeWording"/> el próximo (diario design.md D4). Devuelve null si no lo
/// entiende: es mejor preguntar que leer otros días.
/// </summary>
public static class JournalRangeWording
{
    private const string Past = "(?:pasad[oa]|anterior|ultim[oa])";

    private static readonly string[] Weekdays =
        ["domingo", "lunes", "martes", "miercoles", "jueves", "viernes", "sabado"];

    private static readonly string[] Months =
        ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];

    public static JournalRange? Resolve(string? wording, DateOnly today)
    {
        var text = Regex.Replace(CalendarRangeWording.Fold(wording), @"^(?:(?:en|durante|de) )?(?:(?:el|la|los|las|del) )?", string.Empty);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var month = new DateOnly(today.Year, today.Month, 1);

        switch (text)
        {
            case "hoy": return Day(today);
            case "ayer" or "anoche": return Day(today.AddDays(-1));
            case "anteayer" or "antes de ayer": return Day(today.AddDays(-2));
            case "esta semana": return new(monday, today);
            case "este mes": return new(month, today);
            case "este ano": return new(new DateOnly(today.Year, 1, 1), today);
        }

        if (IsPast(text, "semana")) return new(monday.AddDays(-7), monday.AddDays(-1));
        if (IsPast(text, "mes")) return new(month.AddMonths(-1), month.AddDays(-1));
        if (IsPast(text, "ano")) return new(new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31));

        return Weekday(text, today) ?? LastPeriod(text, today) ?? Month(text, today) ?? Date(text, today);
    }

    private static JournalRange Day(DateOnly day) => new(day, day);

    /// <summary>«semana pasada», «pasada semana», «última semana»…</summary>
    private static bool IsPast(string text, string unit) => Regex.IsMatch(text, $"^(?:{unit} {Past}|{Past} {unit})$");

    private static JournalRange? Weekday(string text, DateOnly today)
    {
        var match = Regex.Match(text, $"^(?:{Past} )?(?<day>{string.Join('|', Weekdays)})(?: {Past})?$");
        if (!match.Success) return null;

        var back = ((int)today.DayOfWeek - Array.IndexOf(Weekdays, match.Groups["day"].Value) + 7) % 7;
        return Day(today.AddDays(-(back == 0 ? 7 : back)));
    }

    /// <summary>«últimos 10 días», «últimas dos semanas», «hace tres días».</summary>
    private static JournalRange? LastPeriod(string text, DateOnly today)
    {
        var ago = Regex.Match(text, @"^hace (?<n>\d{1,3}|[a-z]+) dias?$");
        if (ago.Success)
        {
            return ReminderWording.Amount(ago.Groups["n"].Value) is { } days ? Day(today.AddDays(-days)) : null;
        }

        var last = Regex.Match(text, @"^(?:ultim[oa]s|pasad[oa]s) (?<n>\d{1,3}|[a-z]+) (?<unit>dia|semana|mes)(?:e?s)?$");
        if (!last.Success || ReminderWording.Amount(last.Groups["n"].Value) is not (>= 1 and var n)) return null;

        return last.Groups["unit"].Value switch
        {
            "dia" => new(today.AddDays(1 - n), today),
            "semana" => new(today.AddDays(1 - (7 * n)), today),
            _ => new(today.AddMonths(-n).AddDays(1), today),
        };
    }

    /// <summary>«noviembre», «noviembre de 2025», «noviembre pasado»: sin año, el último que ya ha empezado.</summary>
    private static JournalRange? Month(string text, DateOnly today)
    {
        var match = Regex.Match(text, $@"^(?:mes de )?(?:{Past} )?(?<month>{string.Join('|', Months)})(?: {Past}|(?: del?)? (?<year>(?:19|20)\d\d))?$");
        if (!match.Success) return null;

        var month = Array.IndexOf(Months, match.Groups["month"].Value) + 1;
        var year = match.Groups["year"].Success ? Int(match, "year") : month <= today.Month ? today.Year : today.Year - 1;
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        return new(first, first <= today && last > today ? today : last);
    }

    /// <summary>«3 de noviembre», «3/11/2025», «2025-11-03»: sin año, la última vez que fue ese día.</summary>
    private static JournalRange? Date(string text, DateOnly today)
    {
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso)) return Day(iso);

        var match = Regex.Match(text, $@"^(?:dia )?(?<day>\d\d?)(?: de (?<name>{string.Join('|', Months)})|[/-](?<month>\d\d?))(?:(?: del? |[/-])(?<year>(?:19|20)\d\d))?$");
        if (!match.Success) return null;

        var day = Int(match, "day");
        var month = match.Groups["name"].Success ? Array.IndexOf(Months, match.Groups["name"].Value) + 1 : Int(match, "month");
        if (month is < 1 or > 12 || day < 1) return null;

        if (match.Groups["year"].Success)
        {
            var year = Int(match, "year");
            return day <= DateTime.DaysInMonth(year, month) ? Day(new DateOnly(year, month, day)) : null;
        }

        // Ocho años bastan para encontrar el último 29 de febrero.
        for (var year = today.Year; year >= today.Year - 8; year--)
        {
            if (day <= DateTime.DaysInMonth(year, month) && new DateOnly(year, month, day) is var date && date <= today) return Day(date);
        }

        return null;
    }

    private static int Int(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
}
