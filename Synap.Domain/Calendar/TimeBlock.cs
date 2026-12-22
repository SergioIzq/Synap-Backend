using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Synap.Domain;

/// <summary>
/// Un bloque de tiempo: un evento del calendario del usuario ligado a una de sus tareas
/// (bloques-de-tiempo design.md D1). No tiene tabla: el vínculo va en el `UID` del evento, que todo
/// cliente CalDAV conserva, y el servidor es la única fuente de verdad.
/// </summary>
public static class TimeBlock
{
    public const string UidPrefix = "synap-task-";
    public const int MaxUpcomingPerTask = 20;
    public const int MaxDaysAhead = 365;

    public static readonly TimeSpan MinDuration = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(12);

    public static readonly Error NotFound = Error.NotFound("Bloque de tiempo no encontrado.");
    public static readonly Error MissingId = Error.Validation("Falta el identificador de la reserva.");
    public static readonly Error BadDuration = Error.Validation("Un bloque tiene que durar entre 15 minutos y 12 horas.");
    public static readonly Error AlreadyOver = Error.Validation("Ese rato ya ha pasado. Elige uno que no haya terminado.");
    public static readonly Error TooFarAhead = Error.Validation($"Solo puedes reservar tiempo en los próximos {MaxDaysAhead} días.");
    public static readonly Error TooMany = Error.Validation($"Esta tarea ya tiene {MaxUpcomingPerTask} bloques pendientes. Quita alguno antes de reservar otro.");
    public static readonly Error TaskDone = Error.Validation("La tarea ya está hecha: no se le puede reservar tiempo.");
    public static readonly Error AreaArchived = Error.Validation("El elemento de la tarea está archivado: no se le puede reservar tiempo.");
    public static readonly Error BlockOver = Error.Validation("Ese bloque ya ha terminado y no se puede mover.");
    public static readonly Error ChangeItInYourCalendar = Error.Validation(
        "Este bloque se repite o dura todo el día. Cámbialo en tu aplicación de calendario.");

    public static string UidFor(Guid taskId, Guid blockId) => $"{UidPrefix}{taskId:D}-{blockId:D}";

    /// <summary>La tarea a la que dice pertenecer un evento. Quien llama comprueba que sea del usuario.</summary>
    public static Guid? TaskOf(string? uid)
    {
        const int guid = 36;
        return uid is not null
            && uid.Length == UidPrefix.Length + guid + 1 + guid
            && uid.StartsWith(UidPrefix, StringComparison.OrdinalIgnoreCase)
            && uid[UidPrefix.Length + guid] == '-'
            && Guid.TryParseExact(uid.AsSpan(UidPrefix.Length, guid), "D", out var taskId)
            && Guid.TryParseExact(uid.AsSpan(UidPrefix.Length + guid + 1), "D", out _)
                ? taskId
                : null;
    }

    /// <summary>Las reglas de horas, iguales al reservar y al mover.</summary>
    public static Result CheckTimes(DateTime startUtc, DateTime endUtc, DateTime nowUtc)
    {
        var duration = endUtc - startUtc;
        if (duration < MinDuration || duration > MaxDuration) return Result.Failure(BadDuration);
        if (endUtc <= nowUtc) return Result.Failure(AlreadyOver);
        return startUtc > nowUtc.AddDays(MaxDaysAhead) ? Result.Failure(TooFarAhead) : Result.Success();
    }

    /// <summary>Lo que se repite o dura todo el día solo se cambia en la aplicación de calendario del usuario.</summary>
    public static bool IsMovable(bool isRecurring, bool allDay, DateTime? endUtc, DateTime nowUtc)
        => !isRecurring && !allDay && endUtc > nowUtc;
}
