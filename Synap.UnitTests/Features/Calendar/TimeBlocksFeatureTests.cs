using Microsoft.EntityFrameworkCore;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Application.Features.Calendar;
using Synap.Application.Features.Calendar.Queries;
using Synap.Application.Features.Calendar.TimeBlocks;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Infrastructure.Persistence.Data.Calendar;
using Synap.Shared.Domain.ValueObjects.Ids;
using Synap.UnitTests.Features.Capture;
using Synap.UnitTests.Features.Settings;
using Synap.UnitTests.Services.Calendar;
using StoredCalendar = Synap.Domain.Calendar;

namespace Synap.UnitTests.Features.Calendar;

/// <summary>bloques-de-tiempo 1.1, 1.5 y 1.6 (specs/bloques-de-tiempo).</summary>
public class TimeBlocksFeatureTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private readonly Guid _user = Guid.NewGuid();
    private readonly Guid _area = Guid.NewGuid();
    private readonly FakeTaskRepository _tasks = new();
    private readonly FakeAreas _areas = new();
    private readonly FakeTimeBlockRepository _blocks = new();
    private readonly SpyCalendar _calendar = new();
    private readonly WorkTask _task;

    public TimeBlocksFeatureTests()
    {
        _areas.Add(_area, "Montrel");
        _task = AddTask("Preparar la demo", _area);
    }

    private WorkTask AddTask(string title, Guid area, string? status = null)
    {
        var task = WorkTask.Create(AreaId.CreateFromDatabase(area), title, "Descripción privada", status, null, null, null, null).Value;
        _tasks.Add(task);
        return task;
    }

    private Task<Result<TimeBlockDto>> ReserveAsync(Guid taskId, DateTime start, TimeSpan duration, Guid? id = null)
        => new TimeBlockCommandHandlers(_tasks, _areas, _calendar, new FakeUserContext(_user))
            .Handle(new ReserveTimeBlockCommand(taskId, id ?? Guid.NewGuid(), Guid.NewGuid(), start, start + duration), CancellationToken.None);

    // ---- UID y reglas de horas ----

    [Fact]
    public void The_uid_leads_back_to_the_task_and_nothing_else_does()
    {
        var (task, block) = (Guid.NewGuid(), Guid.NewGuid());
        var uid = TimeBlock.UidFor(task, block);

        Assert.Equal(task, TimeBlock.TaskOf(uid));
        Assert.Equal(task, TimeBlock.TaskOf(uid.ToUpperInvariant()));
        foreach (var other in new[] { null, "", "reunion@example.com", $"synap-task-{task}", uid + "x", uid[1..], $"synap-task-{task}_{block}", $"synap-task-{new string('z', 73)}" })
        {
            Assert.Null(TimeBlock.TaskOf(other));
        }
    }

    [Fact]
    public void The_hours_are_checked()
    {
        Error? Check(double startHours, double hours)
            => TimeBlock.CheckTimes(Now.AddHours(startHours), Now.AddHours(startHours + hours), Now) is { IsFailure: true } failed ? failed.Error : null;

        Assert.Null(Check(1, 0.25));
        Assert.Null(Check(1, 12));
        Assert.Null(Check(-1, 2));
        Assert.Equal(TimeBlock.BadDuration, Check(1, 0.2));
        Assert.Equal(TimeBlock.BadDuration, Check(1, 12.1));
        Assert.Equal(TimeBlock.BadDuration, Check(1, -1));
        Assert.Equal(TimeBlock.AlreadyOver, Check(-2, 1));
        Assert.Equal(TimeBlock.TooFarAhead, Check(366 * 24, 1));
    }

    // ---- Reservar y mover ----

    [Fact]
    public async Task Reserving_sends_only_the_title_of_the_task()
    {
        Assert.True((await ReserveAsync(_task.Id.Value, Now.AddHours(2), TimeSpan.FromHours(1))).IsSuccess);

        Assert.Equal((_task.Id.Value, "Preparar la demo"), (_calendar.Reserved!.TaskId, _calendar.Reserved.Title));
    }

    [Fact]
    public async Task Rejects_a_done_task_an_archived_element_an_unknown_task_and_bad_hours()
    {
        var archived = Guid.NewGuid();
        _areas.Add(archived, "Viejo", archived: true);
        var hour = TimeSpan.FromHours(1);

        Assert.Equal(TimeBlock.TaskDone, (await ReserveAsync(AddTask("Hecha", _area, "done").Id.Value, Now.AddHours(2), hour)).Error);
        Assert.Equal(TimeBlock.AreaArchived, (await ReserveAsync(AddTask("Archivada", archived).Id.Value, Now.AddHours(2), hour)).Error);
        Assert.Equal(WorkTask.NotFound, (await ReserveAsync(Guid.NewGuid(), Now.AddHours(2), hour)).Error);
        Assert.Equal(TimeBlock.BadDuration, (await ReserveAsync(_task.Id.Value, Now.AddHours(2), TimeSpan.FromMinutes(5))).Error);
        Assert.Equal(TimeBlock.MissingId, (await ReserveAsync(_task.Id.Value, Now.AddHours(2), hour, Guid.Empty)).Error);
        Assert.Null(_calendar.Reserved);
    }

    // ---- Consultas ----

    [Fact]
    public async Task Lists_every_pending_block_and_the_last_five_past_ones()
    {
        var calendar = StoredCalendar.Create(UserId.CreateFromDatabase(_user), "https://dav.example.com/p/", "Personal", null);
        var store = new FakeCalendarStore();
        store.All.Add(calendar);
        _blocks.TasksDone[_task.Id.Value] = false;
        foreach (var day in new[] { -8, -7, -6, -5, -4, -3, -2, -1, 1, 2 })
        {
            _blocks.All.Add(CalendarEventResource.Create(
                calendar.Id, calendar.UserId, $"https://dav.example.com/p/{day}.ics", "\"1\"", "x",
                new CalendarEventFields(TimeBlock.UidFor(_task.Id.Value, Guid.NewGuid()), "x", Now.AddDays(day), Now.AddDays(day).AddHours(1), false, false)));
        }

        var handler = new ListTimeBlocksQueryHandler(_blocks, store, new FakeUserContext(_user));
        var blocks = (await handler.Handle(new ListTimeBlocksQuery(_task.Id.Value), CancellationToken.None)).Value;

        Assert.Equal([-5, -4, -3, -2, -1, 1, 2], blocks.Select(b => (int)Math.Round((b.StartUtc - Now).TotalDays)));
        Assert.Equal([false, false, false, false, false, true, true], blocks.Select(b => b.Movable));
        Assert.Equal("Personal", blocks[0].CalendarName);
        Assert.Equal(WorkTask.NotFound, (await handler.Handle(new ListTimeBlocksQuery(Guid.NewGuid()), CancellationToken.None)).Error);
    }

    [Fact]
    public async Task The_calendar_marks_the_blocks_of_own_tasks_and_leaves_the_rest_as_events()
    {
        var (mine, done, unknown, start) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now.AddHours(3));
        _blocks.TasksDone[mine] = false;
        _blocks.TasksDone[done] = true;
        CalendarEvent Event(string title, Guid? task) => new(
            title, start, start.AddHours(1), Block: task is { } id ? new CalendarEventBlock(Guid.NewGuid(), id) : null);
        var reader = new StubReader(
            Event("mía", mine), Event("hecha", done), Event("borrada", unknown), Event("reunión", null), Event("semanal", mine) with { IsRecurring = true });

        var response = (await new GetCalendarEventsQueryHandler(reader, _blocks, new FakeUserContext(_user))
            .Handle(new GetCalendarEventsQuery(Now, Now.AddDays(1), null), CancellationToken.None)).Value;

        Assert.Equal(
            [(mine, false, true), (done, true, true), null, null, (mine, false, false)],
            response.Events.Select(e => e.Block is { } b ? (b.TaskId, b.TaskDone, b.Movable) : ((Guid, bool, bool)?)null));
    }

    /// <summary>Las consultas se traducen a SQL y filtran por dueño, sin base de datos.</summary>
    [Fact]
    public void The_queries_are_translated_and_filter_by_owner()
    {
        using var context = new SynapDbContext(
            new DbContextOptionsBuilder<SynapDbContext>().UseNpgsql("Host=localhost;Database=no_connection").Options);
        var repository = new TimeBlockRepository(context);

        var blocks = repository.ByTaskQuery(_user, _task.Id.Value).ToQueryString();
        Assert.Contains("lower(", blocks);
        Assert.Contains("user_id = ", blocks);
        Assert.Contains("enabled", blocks);
        Assert.Contains("user_id = ", repository.OwnedTasksQuery(_user, [Guid.NewGuid()]).ToQueryString());
    }

    private sealed class StubReader(params CalendarEvent[] events) : ICalendarReader
    {
        public Task<CalendarReadResult> ListEventsAsync(
            Guid userId, DateTime fromUtc, DateTime toUtc, int maxEvents, Guid? areaId = null, CancellationToken cancellationToken = default)
            => Task.FromResult<CalendarReadResult>(new CalendarReadResult.Ok(events, CalendarCopyState.Fresh(DateTime.UtcNow)));

        public Task<IReadOnlyList<CalendarAreaLinks>> ListAreasAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CalendarAreaLinks>>([]);
    }

    private sealed class SpyCalendar : ITimeBlockCalendar
    {
        public NewTimeBlock? Reserved { get; private set; }

        public Task<Result<TimeBlockDto>> ReserveAsync(Guid userId, NewTimeBlock block, CancellationToken cancellationToken = default)
        {
            Reserved = block;
            return Task.FromResult(Result.Success(new TimeBlockDto(
                Guid.NewGuid(), block.CalendarId, "Personal", "#3b82f6", block.StartUtc, block.EndUtc, false, false, true)));
        }

        public Task<Result<TimeBlockDto>> MoveAsync(
            Guid userId, Guid eventId, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Result> RemoveAsync(Guid userId, Guid eventId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
