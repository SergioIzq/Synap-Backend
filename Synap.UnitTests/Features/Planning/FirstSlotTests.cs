using Synap.Application.Features.Calendar;
using Synap.Application.Features.Planning;
using Synap.Domain;

namespace Synap.UnitTests.Features.Planning;

/// <summary>planificar-al-crear-tarea 1.1 y 1.2: specs/planificacion-del-dia «Buscar el primer hueco para una duración».</summary>
public class FirstSlotTests
{
    private const string Madrid = "Europe/Madrid";
    private static readonly DateOnly Monday14 = new(2026, 12, 14);
    private static readonly DateOnly Friday18 = new(2026, 12, 18);
    private static readonly Guid User = Guid.NewGuid();

    /// <summary>Una copia de verdad: solo da los eventos del intervalo pedido, por orden y con su tope.</summary>
    private sealed class Copy(params CalendarEvent[] events) : ICalendarReader
    {
        public List<(DateTime From, DateTime To)> Reads { get; } = [];

        public Task<CalendarReadResult> ListEventsAsync(
            Guid userId, DateTime fromUtc, DateTime toUtc, int maxEvents, Guid? areaId = null, CancellationToken cancellationToken = default)
        {
            Assert.Null(areaId);
            Reads.Add((fromUtc, toUtc));
            return Task.FromResult<CalendarReadResult>(new CalendarReadResult.Ok(
                [.. events.Where(e => e.StartUtc < toUtc && e.EndUtc > fromUtc).OrderBy(e => e.StartUtc).Take(maxEvents)],
                new CalendarCopyState(Local(7), NeedsReconnect: false, SyncFailing: true)));
        }

        public Task<IReadOnlyList<CalendarAreaLinks>> ListAreasAsync(Guid userId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private static DateTime Local(int hour, int minute = 0, DateOnly? day = null)
        => UserClock.ToUtc((day ?? Monday14).ToDateTime(new TimeOnly(hour, minute)), Madrid);

    private static CalendarEvent Event(DateTime start, DateTime end, CalendarEventBlock? block = null) => new("Reunión", start, end, Block: block);

    private static GetFirstSlotQuery Query(int minutes = 60, string from = "09:00", string to = "19:00")
        => new(minutes, TimeOnly.Parse(from), TimeOnly.Parse(to));

    private static async Task<SlotDto?> FindAsync(GetFirstSlotQuery query, DateTime now, params CalendarEvent[] events)
        => (await GetFirstSlotQueryHandler.FindAsync(new Copy(events), User, [], query, now, Madrid, default)).Slot;

    [Fact]
    public async Task The_first_day_with_room_wins()
    {
        var tomorrow = Monday14.AddDays(1);

        var slot = await FindAsync(
            Query(90), Local(8), Event(Local(9), Local(18)), Event(Local(8, day: tomorrow), Local(10, day: tomorrow)));

        Assert.Equal(new SlotDto(Local(10, day: tomorrow), Local(11, 30, tomorrow), false), slot);
    }

    [Fact]
    public async Task From_the_end_of_an_event_it_skips_the_next_one()
    {
        var slot = await FindAsync(
            Query() with { After = Local(11) }, Local(8), Event(Local(10), Local(11)), Event(Local(11), Local(12, 30)));

        Assert.Equal((Local(12, 30), Local(13, 30)), (slot!.StartUtc, slot.EndUtc));
    }

    [Fact]
    public async Task What_does_not_fit_in_the_day_goes_to_the_next()
        => Assert.Equal(Local(9, day: Monday14.AddDays(1)), (await FindAsync(Query(120) with { After = Local(18) }, Local(8)))!.StartUtc);

    [Fact]
    public async Task A_moment_already_over_is_now()
        => Assert.Equal(Local(10, 15), (await FindAsync(Query() with { After = Local(9) }, Local(10, 7)))!.StartUtc);

    [Fact]
    public async Task The_break_is_kept_free()
        => Assert.Equal(Local(15), (await FindAsync(
            Query(90, "13:00") with { BreakFrom = new TimeOnly(14, 0), BreakTo = new TimeOnly(15, 0) }, Local(8)))!.StartUtc);

    [Theory]
    [InlineData(false, 21)]
    [InlineData(true, 19)]
    public async Task Weekends_only_when_asked(bool weekends, int day)
        => Assert.Equal(
            Local(9, day: new DateOnly(2026, 12, day)),
            (await FindAsync(Query() with { Weekends = weekends }, Local(20, day: Friday18)))!.StartUtc);

    [Fact]
    public async Task An_all_day_event_takes_no_time()
        => Assert.Equal(Local(9), (await FindAsync(Query(), Local(8), CalendarEvent.AllDay("Festivo", Monday14)))!.StartUtc);

    [Fact]
    public async Task The_due_day_is_on_time_and_the_next_is_not()
    {
        var full = Event(Local(9), Local(18));

        Assert.False((await FindAsync(Query() with { DueDate = Monday14 }, Local(8), full))!.AfterDueDate);
        Assert.True((await FindAsync(Query(120) with { DueDate = Monday14 }, Local(8), full))!.AfterDueDate);
    }

    [Fact]
    public async Task The_block_being_moved_is_free_time()
    {
        var block = new CalendarEventBlock(Guid.NewGuid(), Guid.NewGuid());
        var events = new[] { Event(Local(9), Local(10), block) };

        Assert.Equal(Local(10), (await FindAsync(Query(), Local(8), events))!.StartUtc);
        Assert.Equal(Local(9), (await FindAsync(Query() with { IgnoreEventId = block.EventId }, Local(8), events))!.StartUtc);
    }

    [Fact]
    public async Task Several_full_weeks_are_read_one_at_a_time()
    {
        var free = Monday14.AddDays(21);
        var copy = new Copy(Event(Local(0), Local(0, day: free)));

        var found = await GetFirstSlotQueryHandler.FindAsync(copy, User, [], Query(), Local(8), Madrid, default);

        Assert.Equal(Local(9, day: free), found.Slot!.StartUtc);
        Assert.Equal(4, copy.Reads.Count);
        Assert.Equal((Local(0), Local(0, day: Monday14.AddDays(7))), copy.Reads[0]);
        Assert.True(found.Calendar!.IsStale);
        Assert.Equal(Local(7), found.Calendar.LastSyncedAt);
    }

    /// <summary>Con un solo tope para la semana, el martes parecería libre.</summary>
    [Fact]
    public async Task More_events_than_the_limit_do_not_hide_a_busy_day()
    {
        var tuesday = Monday14.AddDays(1);
        var monday = Enumerable.Range(0, GetDayPlanQuery.MaxEvents).Select(_ => Event(Local(9), Local(19)));

        var slot = await FindAsync(Query(), Local(8), [.. monday, Event(Local(9, day: tuesday), Local(12, day: tuesday))]);

        Assert.Equal(Local(12, day: tuesday), slot!.StartUtc);
    }

    [Fact]
    public async Task Without_room_in_sixty_days_there_is_no_slot()
    {
        var last = Monday14.AddDays(GetFirstSlotQuery.MaxDaysAhead);
        var busyUntil = (DateOnly day) => Event(Local(0), Local(0, day: day));

        Assert.Null(await FindAsync(Query(), Local(8), busyUntil(last.AddDays(1))));
        Assert.Equal(Local(9, day: last), (await FindAsync(Query(), Local(8), busyUntil(last)))!.StartUtc);
        Assert.Null(await FindAsync(Query(180, "09:00", "11:00"), Local(8)));
    }

    // ---- Hábitos con hora (habitos-con-hora 1.5) ----

    private static Habit Gym(DayOfWeek[]? days = null)
        => Habit.Create(
            Synap.Shared.Domain.ValueObjects.Ids.UserId.CreateFromDatabase(User), "Gimnasio", null, null, days, new DateOnly(2026, 1, 1),
            new TimeOnly(18, 0), 60).Value;

    private static async Task<SlotDto?> FindWithAsync(Habit habit, GetFirstSlotQuery query, DateTime now, params CalendarEvent[] events)
        => (await GetFirstSlotQueryHandler.FindAsync(new Copy(events), User, [habit], query, now, Madrid, default)).Slot;

    [Theory]
    [InlineData(14, 19)] // lunes, programado
    [InlineData(15, 18)] // martes, no
    public async Task A_timed_habit_is_busy_only_on_its_days(int day, int expected)
    {
        var date = new DateOnly(2026, 12, day);

        var slot = await FindWithAsync(Gym([DayOfWeek.Monday]), Query(to: "21:00") with { After = Local(18, day: date) }, Local(8));

        Assert.Equal(Local(expected, day: date), slot!.StartUtc);
    }

    [Fact]
    public async Task A_timed_habit_is_busy_in_every_week_searched()
    {
        var free = Monday14.AddDays(21);

        var slot = await FindWithAsync(Gym(), Query(from: "18:00", to: "20:00"), Local(8), Event(Local(0), Local(0, day: free)));

        Assert.Equal(Local(19, day: free), slot!.StartUtc);
    }

    [Theory]
    [InlineData(2027, 3, 28)]
    [InlineData(2026, 10, 25)]
    public async Task A_habit_keeps_its_wall_clock_hour_on_a_clock_change_day(int year, int month, int day)
    {
        var date = new DateOnly(year, month, day);

        var slot = await FindWithAsync(Gym(), Query(from: "18:00") with { Weekends = true, To = new TimeOnly(21, 0) }, Local(8, day: date));

        Assert.Equal(Local(19, day: date), slot!.StartUtc);
    }

    [Fact]
    public async Task Without_a_calendar_it_still_finds_and_says_so()
    {
        var found = await GetFirstSlotQueryHandler.FindAsync(
            new Briefing.FakeCalendarReader(), User, [], Query(), Local(8), Madrid, default);

        Assert.Equal(Local(9), found.Slot!.StartUtc);
        Assert.Null(found.Calendar);
    }

    [Theory]
    [InlineData(2027, 3, 28)]
    [InlineData(2026, 10, 25)]
    public async Task On_a_clock_change_day_the_hours_are_still_the_wall_clock(int year, int month, int day)
    {
        var date = new DateOnly(year, month, day);

        var slot = await FindAsync(Query() with { Weekends = true }, Local(20, day: date.AddDays(-1)));

        Assert.Equal(new DateTime(year, month, day, 9, 0, 0), UserClock.ToLocal(slot!.StartUtc, Madrid));
    }

    [Fact]
    public void Wrong_requests_are_rejected()
    {
        Assert.Null(GetFirstSlotQueryHandler.Check(Query()));
        Assert.Equal(TimeBlock.BadDuration, GetFirstSlotQueryHandler.Check(Query(5)));
        Assert.Equal(TimeBlock.BadDuration, GetFirstSlotQueryHandler.Check(Query(721)));
        Assert.Equal(TimeBlock.BadDuration, GetFirstSlotQueryHandler.Check(Query() with { Minutes = null }));
        Assert.Equal(GetDayPlanQueryHandler.BadHours, GetFirstSlotQueryHandler.Check(Query(from: "19:00", to: "09:00")));
        Assert.Equal(GetDayPlanQueryHandler.MissingData, GetFirstSlotQueryHandler.Check(Query() with { From = null }));
        Assert.Equal(GetDayPlanQueryHandler.BadBreak, GetFirstSlotQueryHandler.Check(Query() with { BreakFrom = new TimeOnly(14, 0) }));
    }
}
