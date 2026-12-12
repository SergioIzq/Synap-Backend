using Synap.Domain;

namespace Synap.Application.Features.Calendar;

/// <summary>
/// Lee los eventos de la copia de los calendarios activos de un usuario (calendar-store-and-view
/// design.md Decisión 5). Es el único puerto que conocen el asistente, el briefing y la vista, y
/// nunca espera al servidor: sincronizar es cosa de <see cref="ICalendarSynchronizer"/>.
/// </summary>
public interface ICalendarReader
{
    /// <summary>
    /// Las ocurrencias de [<paramref name="fromUtc"/>, <paramref name="toUtc"/>), ordenadas por
    /// inicio y como mucho <paramref name="maxEvents"/>, limitadas a los calendarios ligados al ámbito
    /// <paramref name="areaId"/> si se da (vista-hoy design.md D5). Las repeticiones se expanden en la
    /// zona horaria del usuario. Cada evento lleva el ámbito no archivado de su calendario.
    /// </summary>
    Task<CalendarReadResult> ListEventsAsync(
        Guid userId,
        DateTime fromUtc,
        DateTime toUtc,
        int maxEvents,
        Guid? areaId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Los ámbitos raíz no archivados del usuario, en su orden, con cuántos calendarios activos tiene
    /// ligados cada uno. El asistente los usa para resolver el ámbito que nombra el usuario
    /// (vista-hoy design.md D7).
    /// </summary>
    Task<IReadOnlyList<CalendarAreaLinks>> ListAreasAsync(Guid userId, CancellationToken cancellationToken = default);
}
