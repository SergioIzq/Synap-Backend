using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Domain;

namespace Synap.Application.Features.Calendar;

/// <summary>Un bloque de tiempo tal como lo ve la web.</summary>
public sealed record TimeBlockDto(
    Guid EventId,
    Guid CalendarId,
    string CalendarName,
    string Color,
    DateTime StartUtc,
    DateTime? EndUtc,
    bool IsAllDay,
    bool IsRecurring,
    bool Movable)
{
    // ponytail: una hora flotante (sin zona, rara) se muestra como UTC; si molesta, pasar por IcsOccurrences.
    public static TimeBlockDto From(CalendarEventResource resource, Domain.Calendar calendar, DateTime nowUtc) => new(
        resource.Id.Value,
        calendar.Id.Value,
        calendar.DisplayName,
        calendar.EffectiveColor,
        resource.StartsAtUtc,
        resource.EndsAtUtc,
        resource.AllDay,
        resource.IsRecurring,
        TimeBlock.IsMovable(resource.IsRecurring, resource.AllDay, resource.EndsAtUtc, nowUtc));
}

public sealed record NewTimeBlock(Guid TaskId, string Title, Guid BlockId, Guid CalendarId, DateTime StartUtc, DateTime EndUtc);

/// <summary>
/// Escribe los bloques de tiempo en el servidor CalDAV del usuario y los refleja en la copia
/// (bloques-de-tiempo design.md D2 a D5). Es el único camino por el que Synap escribe en un calendario.
/// </summary>
public interface ITimeBlockCalendar
{
    Task<Result<TimeBlockDto>> ReserveAsync(Guid userId, NewTimeBlock block, CancellationToken cancellationToken = default);

    Task<Result<TimeBlockDto>> MoveAsync(Guid userId, Guid eventId, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken = default);

    Task<Result> RemoveAsync(Guid userId, Guid eventId, CancellationToken cancellationToken = default);
}

/// <summary>Los bloques en la copia. Todo se filtra por el usuario; guarda el <c>IUnitOfWork</c>.</summary>
public interface ITimeBlockRepository
{
    /// <summary>Los eventos ligados a la tarea en calendarios activos, por inicio y sin seguimiento.</summary>
    Task<IReadOnlyList<CalendarEventResource>> ListByTaskAsync(Guid userId, Guid taskId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Con seguimiento; null si no existe, es de otro usuario, su calendario no está activo o no es
    /// un bloque de una tarea del usuario.
    /// </summary>
    Task<CalendarEventResource?> GetBlockAsync(Guid userId, Guid eventId, CancellationToken cancellationToken = default);

    Task<CalendarEventResource?> GetByHrefAsync(Guid userId, Guid calendarId, string href, CancellationToken cancellationToken = default);

    /// <summary>De las tareas indicadas, las que son del usuario y si están hechas.</summary>
    Task<IReadOnlyDictionary<Guid, bool>> OwnedTasksDoneAsync(Guid userId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default);

    void Add(CalendarEventResource resource);

    void Remove(CalendarEventResource resource);
}
