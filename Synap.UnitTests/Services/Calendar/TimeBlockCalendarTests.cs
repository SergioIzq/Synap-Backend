using Synap.Application.Features.Calendar;
using Synap.Domain;
using Synap.Infrastructure.Services.Secrets;
using Synap.Infrastructure.Services.Calendar;
using Synap.Shared.Application.BackgroundJobs;
using Synap.Shared.Domain.ValueObjects.Ids;
using Synap.UnitTests.Features.Settings;
using System.Security.Cryptography;
using StoredCalendar = Synap.Domain.Calendar;

namespace Synap.UnitTests.Services.Calendar;

/// <summary>Un servidor CalDAV en memoria que respeta `If-Match` e `If-None-Match`.</summary>
internal sealed class FakeCalDavServer : ICalDavWriteClient, ICalDavSyncClient
{
    private int _version;

    public Dictionary<string, (string ETag, string Ics)> Resources { get; } = [];
    public int Writes { get; private set; }

    /// <summary>Responde esto a la siguiente escritura en lugar de aplicarla.</summary>
    public CalDavWriteResult? Refuse { get; set; }

    /// <summary>Aplica la escritura, pero la respuesta se pierde.</summary>
    public bool LoseAnswer { get; set; }

    public bool ReadsFail { get; set; }

    public void Put(string href, string ics) => Resources[href] = ($"\"v{++_version}\"", ics);

    private CalDavWriteResult Write(string href, string? etag, Action apply)
    {
        Writes++;
        if (Refuse is { } refused) return refused;
        if (etag is not null && !Resources.ContainsKey(href)) return CalDavWriteResult.Gone;
        if (etag is null ? Resources.ContainsKey(href) : Resources[href].ETag != etag) return CalDavWriteResult.Conflict;
        apply();
        return LoseAnswer ? CalDavWriteResult.Failed : CalDavWriteResult.Ok;
    }

    public Task<CalDavWriteResult> PutAsync(
        Uri resource, CalendarCredentials.CalDav credentials, string ics, string? etag, CancellationToken cancellationToken)
        => Task.FromResult(Write(resource.AbsoluteUri, etag, () => Put(resource.AbsoluteUri, ics)));

    public Task<CalDavWriteResult> DeleteAsync(
        Uri resource, CalendarCredentials.CalDav credentials, string etag, CancellationToken cancellationToken)
        => Task.FromResult(Write(resource.AbsoluteUri, etag, () => Resources.Remove(resource.AbsoluteUri)));

    public Task<CalDavResult<MultigetResult>> MultigetAsync(
        Uri calendar, CalendarCredentials.CalDav credentials, IReadOnlyList<string> hrefs, CancellationToken cancellationToken)
        => Task.FromResult<CalDavResult<MultigetResult>>(ReadsFail
            ? new CalDavResult<MultigetResult>.Failed(CalendarSyncErrors.Unreachable, "sin red")
            : new CalDavResult<MultigetResult>.Ok(new MultigetResult(
                [.. hrefs.Where(Resources.ContainsKey).Select(h => new RemoteResource(h, Resources[h].ETag, Resources[h].Ics))],
                [.. hrefs.Where(h => !Resources.ContainsKey(h))])));

    public Task<CalDavResult<IReadOnlyList<RemoteCalendar>>> ListCalendarsAsync(
        Uri home, CalendarCredentials.CalDav credentials, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<CalDavResult<SyncCollectionChanges>> SyncCollectionAsync(
        Uri calendar, CalendarCredentials.CalDav credentials, string? syncToken, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<CalDavResult<IReadOnlyList<RemoteETag>>> ListETagsAsync(
        Uri calendar, CalendarCredentials.CalDav credentials, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeTimeBlockRepository : ITimeBlockRepository
{
    public List<CalendarEventResource> All { get; } = [];
    public Dictionary<Guid, bool> TasksDone { get; } = [];

    public Task<IReadOnlyList<CalendarEventResource>> ListByTaskAsync(Guid userId, Guid taskId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<CalendarEventResource>>(
            [.. All.Where(e => e.UserId.Value == userId && TimeBlock.TaskOf(e.Uid) == taskId).OrderBy(e => e.StartsAtUtc)]);

    public Task<CalendarEventResource?> GetBlockAsync(Guid userId, Guid eventId, CancellationToken cancellationToken = default)
        => Task.FromResult(All.FirstOrDefault(e => e.Id.Value == eventId && e.UserId.Value == userId
            && TimeBlock.TaskOf(e.Uid) is { } taskId && TasksDone.ContainsKey(taskId)));

    public Task<CalendarEventResource?> GetByHrefAsync(Guid userId, Guid calendarId, string href, CancellationToken cancellationToken = default)
        => Task.FromResult(All.FirstOrDefault(e => e.UserId.Value == userId && e.CalendarId.Value == calendarId && e.Href == href));

    public Task<IReadOnlyDictionary<Guid, bool>> OwnedTasksDoneAsync(Guid userId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, bool>>(TasksDone.Where(t => taskIds.Contains(t.Key)).ToDictionary());

    public void Add(CalendarEventResource resource) => All.Add(resource);

    public void Remove(CalendarEventResource resource) => All.Remove(resource);
}

internal sealed class FakeCalendarStore : ICalendarStore
{
    public List<StoredCalendar> All { get; } = [];

    public Task<IReadOnlyList<StoredCalendar>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<StoredCalendar>>([.. All.Where(c => c.UserId.Value == userId)]);

    public Task<StoredCalendar?> GetForUpdateAsync(Guid userId, Guid calendarId, CancellationToken cancellationToken = default)
        => Task.FromResult(All.FirstOrDefault(c => c.UserId.Value == userId && c.Id.Value == calendarId));

    public Task DeleteEventsAsync(Guid userId, Guid calendarId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task DeleteAllAsync(Guid userId, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>bloques-de-tiempo 1.4 (specs/bloques-de-tiempo).</summary>
public class TimeBlockCalendarTests
{
    private const string Href = "https://dav.example.com/sergio/personal/";
    private const string Title = "Cita con el oncólogo";

    private static readonly DateTime Ten = DateTime.UtcNow.Date.AddDays(3).AddHours(10);

    private readonly Guid _user = Guid.NewGuid();
    private readonly Guid _task = Guid.NewGuid();
    private readonly FakeCalDavServer _server = new();
    private readonly FakeTimeBlockRepository _blocks = new();
    private readonly FakeCalendarStore _calendars = new();
    private readonly FakeCalendarConnectionRepository _connections = new();
    private readonly Lock _lock = new();
    private readonly Jobs _jobs = new();
    private readonly RecordingLogger<TimeBlockCalendar> _log = new();
    private readonly StoredCalendar _personal;
    private readonly CalendarConnection _connection;
    private readonly TimeBlockCalendar _service;

    public TimeBlockCalendarTests()
    {
        var protector = new CalendarCredentialsProtector(new AesGcmSecretProtector(RandomNumberGenerator.GetBytes(32)));
        _connection = _connections.Add(CalendarConnection.Create(
            _user, CalendarProvider.CalDav, "sergio", "https://dav.example.com/sergio/",
            protector.Protect(new CalendarCredentials.CalDav("sergio", "clave")), DateTime.UtcNow));
        _personal = StoredCalendar.Create(UserId.CreateFromDatabase(_user), Href, "Personal", null);
        _calendars.All.Add(_personal);
        _blocks.TasksDone[_task] = false;
        _service = new TimeBlockCalendar(
            _lock, _connections, _calendars, _blocks, new FakeUnitOfWork(), _server, _server, protector, _jobs, _log)
        {
            LockRetryDelay = TimeSpan.Zero,
        };
    }

    private NewTimeBlock Block(Guid? id = null, DateTime? start = null)
        => new(_task, Title, id ?? Guid.NewGuid(), _personal.Id.Value, start ?? Ten, (start ?? Ten).AddHours(1));

    private async Task<TimeBlockDto> ReservedAsync(NewTimeBlock? block = null)
    {
        var result = await _service.ReserveAsync(_user, block ?? Block());
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    [Fact]
    public async Task Reserving_creates_the_event_and_copies_the_servers_version()
    {
        var block = await ReservedAsync();

        var (href, resource) = Assert.Single(_server.Resources);
        Assert.StartsWith($"{Href}synap-task-{_task}-", href);
        Assert.Contains(Title, resource.Ics);
        var copy = Assert.Single(_blocks.All);
        Assert.Equal((href, resource.ETag, _task), (copy.Href, copy.ETag, TimeBlock.TaskOf(copy.Uid)));
        Assert.Equal((Ten, Ten.AddHours(1), true), (block.StartUtc, block.EndUtc, block.Movable));
        Assert.Equal((0, 0), (_lock.Held, _jobs.Count));
    }

    [Fact]
    public async Task Repeating_a_reservation_whose_answer_was_lost_does_not_duplicate_it()
    {
        var request = Block();
        _server.LoseAnswer = true;
        Assert.Equal(CalendarErrors.WriteUnreachable, (await _service.ReserveAsync(_user, request)).Error);
        Assert.Empty(_blocks.All);
        Assert.Equal(1, _jobs.Count);

        _server.LoseAnswer = false;
        await ReservedAsync(request);
        await ReservedAsync(request);

        Assert.Single(_server.Resources);
        Assert.Single(_blocks.All);
        Assert.Equal(2, _server.Writes);
    }

    [Fact]
    public async Task If_it_cannot_be_read_back_what_was_sent_is_kept_without_a_version()
    {
        _server.ReadsFail = true;

        var block = await ReservedAsync();

        Assert.Null(Assert.Single(_blocks.All).ETag);
        Assert.Equal(Ten, block.StartUtc);
    }

    [Fact]
    public async Task Moving_changes_the_hours_and_keeps_the_rest_of_the_event()
    {
        var block = await ReservedAsync();
        var href = _server.Resources.Keys.Single();
        _server.Put(href, _server.Resources[href].Ics.Replace("END:VEVENT", "LOCATION:Biblioteca\r\nEND:VEVENT"));
        _blocks.All[0].Replace(_server.Resources[href].ETag, _server.Resources[href].Ics, IcsFields.TryRead(_server.Resources[href].Ics)!);

        var moved = await _service.MoveAsync(_user, block.EventId, Ten.AddHours(6), Ten.AddHours(8));

        Assert.Equal((block.EventId, Ten.AddHours(6), (DateTime?)Ten.AddHours(8)), (moved.Value.EventId, moved.Value.StartUtc, moved.Value.EndUtc));
        Assert.Contains("LOCATION:Biblioteca", _server.Resources[href].Ics);
        Assert.Equal(_server.Resources[href].ETag, _blocks.All[0].ETag);
    }

    [Fact]
    public async Task A_block_changed_elsewhere_is_not_overwritten_nor_removed_and_the_copy_catches_up()
    {
        var block = await ReservedAsync();
        var href = _server.Resources.Keys.Single();
        var fromPhone = TimeBlockIcs.Move(_server.Resources[href].Ics, Ten.AddHours(2), Ten.AddHours(3), DateTime.UtcNow)!;

        _server.Put(href, fromPhone);
        var moved = await _service.MoveAsync(_user, block.EventId, Ten.AddHours(6), Ten.AddHours(7));
        Assert.Equal(CalendarErrors.ChangedInCalendar, moved.Error);
        Assert.Equal(Ten.AddHours(2), _blocks.All[0].StartsAtUtc);

        _server.Put(href, fromPhone);
        Assert.Equal(CalendarErrors.ChangedInCalendar, (await _service.RemoveAsync(_user, block.EventId)).Error);
        Assert.Equal(fromPhone, _server.Resources[href].Ics);
    }

    [Fact]
    public async Task Removing_deletes_the_event_even_if_it_was_already_gone()
    {
        var first = await ReservedAsync();
        Assert.True((await _service.RemoveAsync(_user, first.EventId)).IsSuccess);
        Assert.Empty(_server.Resources);

        var second = await ReservedAsync();
        _server.Resources.Clear();
        Assert.True((await _service.RemoveAsync(_user, second.EventId)).IsSuccess);
        Assert.Empty(_blocks.All);
    }

    [Fact]
    public async Task Moving_a_block_deleted_elsewhere_fails_and_removes_it_from_the_copy()
    {
        var block = await ReservedAsync();
        _server.Resources.Clear();

        Assert.Equal(CalendarErrors.ChangedInCalendar, (await _service.MoveAsync(_user, block.EventId, Ten, Ten.AddHours(2))).Error);
        Assert.Empty(_blocks.All);
        Assert.Empty(_server.Resources);
    }

    [Fact]
    public async Task Without_a_known_version_it_is_read_first_and_nothing_is_written_if_it_cannot_be()
    {
        _server.ReadsFail = true;
        var block = await ReservedAsync();
        var writes = _server.Writes;

        Assert.Equal(CalendarErrors.WriteUnreachable, (await _service.RemoveAsync(_user, block.EventId)).Error);
        Assert.Equal(CalendarErrors.WriteUnreachable, (await _service.MoveAsync(_user, block.EventId, Ten, Ten.AddHours(2))).Error);
        Assert.Equal(writes, _server.Writes);

        _server.ReadsFail = false;
        Assert.True((await _service.MoveAsync(_user, block.EventId, Ten, Ten.AddHours(2))).IsSuccess);
    }

    [Theory]
    [InlineData("RRULE:FREQ=WEEKLY")]
    [InlineData("DTSTART;VALUE=DATE:20991224")]
    public async Task A_block_that_repeats_or_lasts_all_day_is_not_moved(string property)
    {
        var href = $"{Href}repetido.ics";
        var start = property.StartsWith("DTSTART") ? property : $"DTSTART:20991224T100000Z\r\n{property}";
        _server.Put(href, $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:{TimeBlock.UidFor(_task, Guid.NewGuid())}\r\n{start}\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
        var copy = CalendarEventResource.Create(
            _personal.Id, _personal.UserId, href, _server.Resources[href].ETag, _server.Resources[href].Ics, IcsFields.TryRead(_server.Resources[href].Ics)!);
        _blocks.All.Add(copy);

        Assert.Equal(TimeBlock.ChangeItInYourCalendar, (await _service.MoveAsync(_user, copy.Id.Value, Ten, Ten.AddHours(1))).Error);
        Assert.Equal(copy.IsRecurring, (await _service.RemoveAsync(_user, copy.Id.Value)).IsFailure);
        Assert.Equal(copy.IsRecurring ? 0 : 1, _server.Writes);
    }

    /// <summary>La única puerta de escritura: un evento que no es un bloque propio nunca llega al servidor.</summary>
    [Fact]
    public async Task Only_blocks_of_the_users_own_tasks_reach_the_server()
    {
        CalendarEventResource Event(string uid, Guid owner)
        {
            var resource = CalendarEventResource.Create(
                _personal.Id, UserId.CreateFromDatabase(owner), $"{Href}{Guid.NewGuid()}.ics", "\"x\"", "x",
                new CalendarEventFields(uid, "Reunión", Ten, Ten.AddHours(1), false, false));
            _blocks.All.Add(resource);
            return resource;
        }

        foreach (var resource in new[]
        {
            Event("reunion@example.com", _user),
            Event(TimeBlock.UidFor(Guid.NewGuid(), Guid.NewGuid()), _user),
            Event(TimeBlock.UidFor(_task, Guid.NewGuid()), Guid.NewGuid()),
        })
        {
            Assert.Equal(TimeBlock.NotFound, (await _service.MoveAsync(_user, resource.Id.Value, Ten, Ten.AddHours(2))).Error);
            Assert.Equal(TimeBlock.NotFound, (await _service.RemoveAsync(_user, resource.Id.Value)).Error);
        }

        Assert.Equal(0, _server.Writes);
    }

    [Fact]
    public async Task A_read_only_calendar_does_not_ask_to_reconnect_but_a_rejected_password_does()
    {
        _server.Refuse = CalDavWriteResult.ReadOnly;
        Assert.Equal(CalendarErrors.ReadOnlyCalendar, (await _service.ReserveAsync(_user, Block())).Error);
        Assert.False(_connection.NeedsReconnect);

        _server.Refuse = CalDavWriteResult.Rejected;
        Assert.Equal(CalendarErrors.NeedsReconnect, (await _service.ReserveAsync(_user, Block())).Error);
        Assert.True(_connection.NeedsReconnect);

        // Marcada, ya no se intenta nada.
        var writes = _server.Writes;
        Assert.Equal(CalendarErrors.NeedsReconnect, (await _service.ReserveAsync(_user, Block())).Error);
        Assert.Equal(writes, _server.Writes);
        Assert.Empty(_blocks.All);
        Assert.Equal(0, _jobs.Count);
    }

    [Fact]
    public async Task Rejects_an_unknown_or_disabled_calendar_and_too_many_blocks()
    {
        Assert.Equal(StoredCalendar.NotFound, (await _service.ReserveAsync(_user, Block() with { CalendarId = Guid.NewGuid() })).Error);

        for (var i = 0; i < TimeBlock.MaxUpcomingPerTask; i++) await ReservedAsync(Block(start: Ten.AddDays(i)));
        Assert.Equal(TimeBlock.TooMany, (await _service.ReserveAsync(_user, Block())).Error);

        _personal.Disable();
        Assert.Equal(StoredCalendar.NotFound, (await _service.ReserveAsync(_user, Block())).Error);
        Assert.Equal(TimeBlock.MaxUpcomingPerTask, _server.Writes);
    }

    [Fact]
    public async Task Waits_for_a_running_sync_and_gives_up_after_a_while()
    {
        _lock.BusyFor = 3;
        await ReservedAsync();

        _lock.BusyFor = int.MaxValue;
        Assert.Equal(CalendarErrors.SyncInProgress, (await _service.ReserveAsync(_user, Block())).Error);
        Assert.Equal(1, _server.Writes);
    }

    [Fact]
    public async Task Without_a_connection_nothing_is_attempted()
    {
        _connections.Connections.Clear();

        Assert.Equal(CalendarErrors.NotConnected, (await _service.ReserveAsync(_user, Block())).Error);
        Assert.Equal((0, 0), (_server.Writes, _lock.Held));
    }

    [Fact]
    public async Task The_logs_never_carry_the_title()
    {
        foreach (var refusal in Enum.GetValues<CalDavWriteResult>().Where(r => r != CalDavWriteResult.Ok))
        {
            _server.Refuse = refusal;
            await _service.ReserveAsync(_user, Block());
        }

        Assert.NotEmpty(_log.Records);
        Assert.False(_log.Mentions("oncólogo"));
    }

    private sealed class Lock : ICalendarSyncLock, IAsyncDisposable
    {
        public int BusyFor { get; set; }
        public int Held { get; private set; }

        public Task<IAsyncDisposable?> TryAcquireAsync(Guid userId, CancellationToken cancellationToken)
        {
            if (BusyFor-- > 0) return Task.FromResult<IAsyncDisposable?>(null);
            Held++;
            return Task.FromResult<IAsyncDisposable?>(this);
        }

        public ValueTask DisposeAsync()
        {
            Held--;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Jobs : IBackgroundJobQueue
    {
        public int Count { get; private set; }

        public void Enqueue(Func<IServiceProvider, CancellationToken, Task> job) => Count++;
    }
}
