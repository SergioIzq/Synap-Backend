namespace Synap.Domain;

/// <summary>
/// Una ocurrencia de un evento del calendario de un usuario, leída de la copia
/// (calendar-store-and-view design.md Decisión 5). Una repetición devuelve una por ocurrencia.
///
/// <see cref="AllDayDate"/> tiene valor cuando el evento dura todo el día: es el día anotado en el
/// calendario, que no debe moverse con la zona horaria del usuario. En ese caso
/// <see cref="StartUtc"/> y <see cref="EndUtc"/> son la medianoche UTC de ese día y del siguiente,
/// solo para poder ordenar.
///
/// <see cref="Calendar"/> es el calendario del que viene, con su color y su ámbito; null solo en
/// los eventos que construyen los tests.
/// </summary>
public sealed record CalendarEvent(
    string Title,
    DateTime StartUtc,
    DateTime EndUtc,
    DateOnly? AllDayDate = null,
    string? Location = null,
    string? Description = null,
    CalendarEventSource? Calendar = null,
    bool IsRecurring = false,
    CalendarEventBlock? Block = null)
{
    public bool IsAllDay => AllDayDate is not null;

    /// <summary>El ámbito del calendario del que viene; null si no tiene, está archivado o no se sabe.</summary>
    public CalendarArea? Area => Calendar?.Area;

    /// <summary>Un evento de todo el día del <paramref name="date"/> anotado, que dura <paramref name="days"/> días.</summary>
    public static CalendarEvent AllDay(
        string title, DateOnly date, int days = 1, string? location = null, string? description = null)
    {
        var start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        return new CalendarEvent(title, start, start.AddDays(Math.Max(1, days)), date, location, description);
    }
}

/// <summary>
/// El evento dice ser un bloque de tiempo de <paramref name="TaskId"/>; quien lo muestra comprueba
/// que esa tarea sea del usuario (bloques-de-tiempo design.md D1).
/// </summary>
public sealed record CalendarEventBlock(Guid EventId, Guid TaskId);

/// <summary>El calendario de un evento: lo que la vista y el briefing necesitan para pintarlo y agruparlo.</summary>
public sealed record CalendarEventSource(Guid CalendarId, string Name, string Color, CalendarArea? Area = null);

/// <summary>
/// El ámbito no archivado de un calendario (vista-hoy design.md D5). <see cref="Position"/> es su
/// orden entre los ámbitos del usuario, con el que el briefing ordena los grupos.
/// </summary>
public sealed record CalendarArea(Guid Id, string Name, int Position);

/// <summary>Un ámbito raíz no archivado y cuántos calendarios activos tiene ligados.</summary>
public sealed record CalendarAreaLinks(CalendarArea Area, int ActiveCalendars);

/// <summary>De dónde viene la conexión. Solo lo conocen la conexión y el despachador de lectura.</summary>
public enum CalendarProvider
{
    CalDav,
}
