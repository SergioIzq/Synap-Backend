using Microsoft.Extensions.Logging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Application.Features.Calendar;
using Synap.Domain;
using Synap.Shared.Application.BackgroundJobs;
using StoredCalendar = Synap.Domain.Calendar;

namespace Synap.Infrastructure.Services.Calendar;

/// <summary>
/// Reserva, mueve y quita bloques en el servidor (bloques-de-tiempo design.md D2 a D5). Cada
/// operación toma el candado de la sincronización, escribe con condición y relee lo que quedó en el
/// servidor antes de guardarlo en la copia. Si algo falla, la copia se queda como estaba.
///
/// Los registros llevan solo ids; nunca un título ni un `.ics`.
/// </summary>
public sealed class TimeBlockCalendar : ITimeBlockCalendar
{
    private const int LockAttempts = 10;

    private readonly ICalendarSyncLock _lock;
    private readonly ICalendarConnectionWriteRepository _connections;
    private readonly ICalendarStore _calendars;
    private readonly ITimeBlockRepository _blocks;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICalDavWriteClient _writer;
    private readonly ICalDavSyncClient _reader;
    private readonly CalendarCredentialsProtector _credentialsProtector;
    private readonly IBackgroundJobQueue _jobs;
    private readonly ILogger<TimeBlockCalendar> _logger;

    public TimeBlockCalendar(
        ICalendarSyncLock syncLock, ICalendarConnectionWriteRepository connections, ICalendarStore calendars,
        ITimeBlockRepository blocks, IUnitOfWork unitOfWork, ICalDavWriteClient writer, ICalDavSyncClient reader,
        CalendarCredentialsProtector credentialsProtector, IBackgroundJobQueue jobs, ILogger<TimeBlockCalendar> logger)
    {
        _lock = syncLock;
        _connections = connections;
        _calendars = calendars;
        _blocks = blocks;
        _unitOfWork = unitOfWork;
        _writer = writer;
        _reader = reader;
        _credentialsProtector = credentialsProtector;
        _jobs = jobs;
        _logger = logger;
    }

    /// <summary>Espera entre intentos de tomar el candado: con <see cref="LockAttempts"/>, unos 5 segundos.</summary>
    internal TimeSpan LockRetryDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    private sealed record Session(CalendarConnection Connection, CalendarCredentials.CalDav Credentials);

    public Task<Result<TimeBlockDto>> ReserveAsync(Guid userId, NewTimeBlock block, CancellationToken cancellationToken = default)
        => WithCalendarAsync(userId, session => ReserveAsync(session, userId, block), cancellationToken);

    public Task<Result<TimeBlockDto>> MoveAsync(
        Guid userId, Guid eventId, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken = default)
        => WithCalendarAsync(userId, session => MoveAsync(session, userId, eventId, startUtc, endUtc), cancellationToken);

    public async Task<Result> RemoveAsync(Guid userId, Guid eventId, CancellationToken cancellationToken = default)
    {
        var removed = await WithCalendarAsync(userId, session => RemoveAsync(session, userId, eventId), cancellationToken);
        return removed.IsFailure ? Result.Failure(removed.Error) : Result.Success();
    }

    // Desde que se tiene el candado nada se cancela: si el usuario cierra la página a mitad de una
    // escritura, la copia tiene que acabar igual que el servidor. El HttpClient ya limita la espera.

    private async Task<Result<TimeBlockDto>> ReserveAsync(Session session, Guid userId, NewTimeBlock block)
    {
        var calendar = await _calendars.GetForUpdateAsync(userId, block.CalendarId, CancellationToken.None);
        if (calendar is not { Enabled: true }) return Result.Failure<TimeBlockDto>(StoredCalendar.NotFound);

        var now = DateTime.UtcNow;
        var uid = TimeBlock.UidFor(block.TaskId, block.BlockId);
        var existing = await _blocks.ListByTaskAsync(userId, block.TaskId, CancellationToken.None);
        if (existing.FirstOrDefault(b => string.Equals(b.Uid, uid, StringComparison.OrdinalIgnoreCase)) is { } repeated)
        {
            var itsCalendar = await _calendars.GetForUpdateAsync(userId, repeated.CalendarId.Value, CancellationToken.None);
            return Result.Success(TimeBlockDto.From(repeated, itsCalendar ?? calendar, now));
        }

        if (existing.Count(b => !(b.EndsAtUtc <= now)) >= TimeBlock.MaxUpcomingPerTask)
        {
            return Result.Failure<TimeBlockDto>(TimeBlock.TooMany);
        }

        var href = $"{calendar.Href.TrimEnd('/')}/{uid}.ics";
        var ics = TimeBlockIcs.Create(uid, block.Title, block.StartUtc, block.EndUtc, now);
        var written = await _writer.PutAsync(new Uri(href), session.Credentials, ics, etag: null, CancellationToken.None);

        // Un conflicto al crear es que esa reserva ya llegó: se trae y se devuelve (specs «Respuesta perdida»).
        if (written is not (CalDavWriteResult.Ok or CalDavWriteResult.Conflict))
        {
            return Result.Failure<TimeBlockDto>(await RefusedAsync(session, written));
        }

        var stored = await RefreshAsync(session, calendar, href, written == CalDavWriteResult.Ok ? ics : null);
        return stored is null
            ? Result.Failure<TimeBlockDto>(CalendarErrors.WriteUnreachable)
            : Result.Success(TimeBlockDto.From(stored, calendar, now));
    }

    private async Task<Result<TimeBlockDto>> MoveAsync(Session session, Guid userId, Guid eventId, DateTime startUtc, DateTime endUtc)
    {
        var (block, calendar, error) = await FindAsync(session, userId, eventId);
        if (block is null || calendar is null) return Result.Failure<TimeBlockDto>(error ?? CalendarErrors.ChangedInCalendar);

        var now = DateTime.UtcNow;
        if (block.IsRecurring || block.AllDay) return Result.Failure<TimeBlockDto>(TimeBlock.ChangeItInYourCalendar);
        if (block.EndsAtUtc <= now) return Result.Failure<TimeBlockDto>(TimeBlock.BlockOver);
        if (TimeBlockIcs.Move(block.Ics, startUtc, endUtc, now) is not { } ics)
        {
            return Result.Failure<TimeBlockDto>(TimeBlock.ChangeItInYourCalendar);
        }

        var written = await _writer.PutAsync(new Uri(block.Href), session.Credentials, ics, block.ETag!, CancellationToken.None);
        if (written is CalDavWriteResult.Conflict or CalDavWriteResult.Gone)
        {
            await RefreshAsync(session, calendar, block.Href, sent: null);
            return Result.Failure<TimeBlockDto>(CalendarErrors.ChangedInCalendar);
        }

        if (written != CalDavWriteResult.Ok) return Result.Failure<TimeBlockDto>(await RefusedAsync(session, written));

        var stored = await RefreshAsync(session, calendar, block.Href, ics);
        return stored is null
            ? Result.Failure<TimeBlockDto>(CalendarErrors.ChangedInCalendar)
            : Result.Success(TimeBlockDto.From(stored, calendar, now));
    }

    private async Task<Result<bool>> RemoveAsync(Session session, Guid userId, Guid eventId)
    {
        var (block, calendar, error) = await FindAsync(session, userId, eventId);
        if (error is not null) return Result.Failure<bool>(error);

        // Al buscar su versión resultó que ya no estaba: quitado.
        if (block is null || calendar is null) return Result.Success(true);
        if (block.IsRecurring) return Result.Failure<bool>(TimeBlock.ChangeItInYourCalendar);

        var written = await _writer.DeleteAsync(new Uri(block.Href), session.Credentials, block.ETag!, CancellationToken.None);
        switch (written)
        {
            case CalDavWriteResult.Ok or CalDavWriteResult.Gone:
                _blocks.Remove(block);
                await _unitOfWork.SaveChangesAsync(CancellationToken.None);
                return Result.Success(true);
            case CalDavWriteResult.Conflict:
                return await RefreshAsync(session, calendar, block.Href, sent: null) is null
                    ? Result.Success(true)
                    : Result.Failure<bool>(CalendarErrors.ChangedInCalendar);
            default:
                return Result.Failure<bool>(await RefusedAsync(session, written));
        }
    }

    /// <summary>
    /// El bloque y su calendario, siempre con la versión del servidor: sin ella no se escribe. Sin
    /// error y sin bloque es que el servidor ya no lo tiene.
    /// </summary>
    private async Task<(CalendarEventResource? Block, StoredCalendar? Calendar, Error? Error)> FindAsync(Session session, Guid userId, Guid eventId)
    {
        var block = await _blocks.GetBlockAsync(userId, eventId, CancellationToken.None);
        var calendar = block is null ? null : await _calendars.GetForUpdateAsync(userId, block.CalendarId.Value, CancellationToken.None);
        if (block is null || calendar is null) return (null, null, TimeBlock.NotFound);
        if (block.ETag is not null) return (block, calendar, null);

        block = await RefreshAsync(session, calendar, block.Href, sent: null);
        return block is { ETag: null } ? (null, null, CalendarErrors.WriteUnreachable) : (block, calendar, null);
    }

    /// <summary>
    /// Trae a la copia lo que el servidor tiene en <paramref name="href"/> y lo devuelve; null si ya
    /// no está. Si no se puede leer queda <paramref name="sent"/> sin versión, que la siguiente
    /// sincronización corrige, o lo que ya hubiera (design.md D3).
    /// </summary>
    private async Task<CalendarEventResource?> RefreshAsync(Session session, StoredCalendar calendar, string href, string? sent)
    {
        var current = await _blocks.GetByHrefAsync(calendar.UserId.Value, calendar.Id.Value, href, CancellationToken.None);
        var answer = await _reader.MultigetAsync(new Uri(calendar.Href), session.Credentials, [href], CancellationToken.None);
        var result = (answer as CalDavResult<MultigetResult>.Ok)?.Value;

        var (ics, etag) = result?.Resources.FirstOrDefault() is { } resource ? (resource.Ics, resource.ETag) : (sent, null);
        if (ics is not null && IcsFields.TryRead(ics) is { } fields)
        {
            if (current is null)
            {
                current = CalendarEventResource.Create(calendar.Id, calendar.UserId, href, etag, ics, fields);
                _blocks.Add(current);
            }
            else
            {
                current.Replace(etag, ics, fields);
            }
        }
        else if (current is not null && result?.Missing.Count > 0)
        {
            _blocks.Remove(current);
            current = null;
        }

        await _unitOfWork.SaveChangesAsync(CancellationToken.None);
        return current;
    }

    private async Task<Error> RefusedAsync(Session session, CalDavWriteResult written)
    {
        switch (written)
        {
            case CalDavWriteResult.Rejected:
                _logger.LogWarning("Calendario de {UserId} marcado para reconectar al escribir un bloque", session.Connection.UserId.Value);
                session.Connection.MarkNeedsReconnect(DateTime.UtcNow);
                await _unitOfWork.SaveChangesAsync(CancellationToken.None);
                return CalendarErrors.NeedsReconnect;
            case CalDavWriteResult.ReadOnly:
                return CalendarErrors.ReadOnlyCalendar;
            default:
                return CalendarErrors.WriteUnreachable;
        }
    }

    /// <summary>
    /// Ejecuta <paramref name="action"/> con el candado del usuario y sus credenciales. Un fallo del
    /// que no se sabe si llegó a aplicarse encola una sincronización, ya sin el candado (design.md D4 y D5).
    /// </summary>
    private async Task<Result<T>> WithCalendarAsync<T>(
        Guid userId, Func<Session, Task<Result<T>>> action, CancellationToken cancellationToken)
    {
        Result<T> result;

        var held = await AcquireAsync(userId, cancellationToken);
        if (held is null) return Result.Failure<T>(CalendarErrors.SyncInProgress);

        await using (held)
        {
            var connection = await _connections.GetByIdAsync(userId, cancellationToken);
            if (connection is null) return Result.Failure<T>(CalendarErrors.NotConnected);
            if (connection.NeedsReconnect
                || _credentialsProtector.TryRead(connection.Provider, connection.CredentialsEncrypted) is not CalendarCredentials.CalDav credentials)
            {
                return Result.Failure<T>(CalendarErrors.NeedsReconnect);
            }

            result = await action(new Session(connection, credentials));
        }

        if (result.IsFailure && result.Error == CalendarErrors.WriteUnreachable)
        {
            CalendarSyncJobs.Enqueue(_jobs, userId);
        }

        return result;
    }

    private async Task<IAsyncDisposable?> AcquireAsync(Guid userId, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var held = await _lock.TryAcquireAsync(userId, cancellationToken);
            if (held is not null || attempt == LockAttempts) return held;
            await Task.Delay(LockRetryDelay, cancellationToken);
        }
    }
}
