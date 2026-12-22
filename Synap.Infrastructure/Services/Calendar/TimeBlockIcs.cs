using Ical.Net.DataTypes;
using Ical.Net.Serialization;
using System.Globalization;
using VEvent = Ical.Net.CalendarComponents.CalendarEvent;

namespace Synap.Infrastructure.Services.Calendar;

/// <summary>El `.ics` de un bloque de tiempo (bloques-de-tiempo design.md D2). Las horas van en UTC.</summary>
public static class TimeBlockIcs
{
    private static readonly string[] Rewritten = ["DTSTART", "DTEND", "DURATION", "DTSTAMP", "LAST-MODIFIED", "SEQUENCE"];

    /// <summary>De la tarea solo lleva el título.</summary>
    public static string Create(string uid, string title, DateTime startUtc, DateTime endUtc, DateTime nowUtc)
    {
        var calendar = new Ical.Net.Calendar();
        calendar.Events.Add(new VEvent
        {
            Uid = uid,
            Summary = title,
            DtStamp = Utc(nowUtc),
            DtStart = Utc(startUtc),
            DtEnd = Utc(endUtc),
        });
        return new CalendarSerializer().SerializeToString(calendar)!;
    }

    /// <summary>
    /// Cambia solo las horas y la versión. Se edita el texto y no se vuelve a serializar, para que
    /// todo lo demás (alarmas, propiedades de otros clientes) quede exactamente como estaba.
    /// Null si no hay exactamente un VEVENT.
    /// </summary>
    public static string? Move(string ics, DateTime startUtc, DateTime endUtc, DateTime nowUtc)
    {
        var output = new List<string>();
        var components = new Stack<string>();
        var (events, sequence, skipping) = (0, 0, false);

        foreach (var line in ics.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'))
        {
            // Una línea que empieza por espacio continúa la anterior (RFC 5545, 3.1).
            if (line.StartsWith(' ') || line.StartsWith('\t'))
            {
                if (!skipping) output.Add(line);
                continue;
            }

            var name = line.Split(':', ';')[0].Trim().ToUpperInvariant();
            var value = line[(line.IndexOf(':') + 1)..].Trim();
            var inEvent = components.TryPeek(out var component) && component == "VEVENT";

            skipping = inEvent && Rewritten.Contains(name);
            if (skipping)
            {
                if (name == "SEQUENCE" && int.TryParse(value, CultureInfo.InvariantCulture, out var current)) sequence = current;
                continue;
            }

            if (name == "BEGIN")
            {
                components.Push(value.ToUpperInvariant());
                if (components.Peek() == "VEVENT") events++;
            }
            else if (name == "END" && components.Count > 0)
            {
                components.Pop();
                if (inEvent)
                {
                    output.AddRange([
                        $"DTSTAMP:{Stamp(nowUtc)}",
                        $"LAST-MODIFIED:{Stamp(nowUtc)}",
                        $"SEQUENCE:{sequence + 1}",
                        $"DTSTART:{Stamp(startUtc)}",
                        $"DTEND:{Stamp(endUtc)}",
                    ]);
                }
            }

            output.Add(line);
        }

        return events == 1 ? string.Join("\r\n", output) + "\r\n" : null;
    }

    private static string Stamp(DateTime utc) => utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static CalDateTime Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
