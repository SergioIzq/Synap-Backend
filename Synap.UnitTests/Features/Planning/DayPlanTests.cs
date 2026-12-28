using Synap.Application.Features.Calendar;
using Synap.Application.Features.Planning;
using Synap.Domain;

namespace Synap.UnitTests.Features.Planning;

/// <summary>planificar-mi-dia 1.5: el plan con datos ya leídos, en la zona del usuario.</summary>
public class DayPlanTests
{
    private const string Madrid = "Europe/Madrid";
    private static readonly DateOnly Monday14 = new(2026, 12, 14);

    // Las 8:00 en Madrid.
    private static readonly DateTime Now = new(2026, 12, 14, 7, 0, 0, DateTimeKind.Utc);

    private static GetDayPlanQuery Query(string from = "09:00", string to = "19:00", string? breakFrom = null, string? breakTo = null, DateOnly? date = null)
        => new(date ?? Monday14, TimeOnly.Parse(from), TimeOnly.Parse(to),
            breakFrom is null ? null : TimeOnly.Parse(breakFrom), breakTo is null ? null : TimeOnly.Parse(breakTo));

    private static PlanCandidate Task(string title, int? minutes = null, Guid? id = null) => new(
        new TaskSummary(id ?? Guid.NewGuid(), title, "todo", "medium", Monday14, Guid.NewGuid(), "Web", null, 0, 0, Now, null, minutes),
        Guid.NewGuid(), "Montrel");

    private static CalendarReadResult Copy(params CalendarEvent[] events) => new CalendarReadResult.Ok(events, CalendarCopyState.Fresh(Now));

    /// <summary>Una hora local de Madrid ese día, en UTC.</summary>
    private static DateTime Local(int hour, int minute = 0, DateOnly? day = null)
        => UserClock.ToUtc((day ?? Monday14).ToDateTime(new TimeOnly(hour, minute)), Madrid);

    [Fact]
    public void Hours_are_the_users_and_unestimated_tasks_assume_an_hour()
    {
        var plan = GetDayPlanQueryHandler.Build(Query(), Now, Madrid, [Task("Sin estimar"), Task("Corta", 30)], Copy());

        Assert.Equal([Local(9), Local(10)], plan.Items.Select(i => i.StartUtc));
        Assert.Equal([(60, true), (30, false)], plan.Items.Select(i => (i.Minutes, i.DurationAssumed)));
        Assert.Equal(Local(10, 30), plan.Items[1].EndUtc);
    }

    [Fact]
    public void Today_never_starts_before_now()
        => Assert.Equal(Local(10, 15), GetDayPlanQueryHandler.Build(Query(), Local(10, 7), Madrid, [Task("A")], Copy()).Items[0].StartUtc);

    [Fact]
    public void The_break_is_kept_free()
        => Assert.Equal(Local(15), GetDayPlanQueryHandler
            .Build(Query("13:00", "17:00", "14:00", "15:00"), Now, Madrid, [Task("A", 90)], Copy()).Items[0].StartUtc);

    [Fact]
    public void An_all_day_event_is_shown_but_takes_no_time()
    {
        var plan = GetDayPlanQueryHandler.Build(Query(), Now, Madrid, [Task("A")], Copy(CalendarEvent.AllDay("Festivo", Monday14)));

        Assert.Equal(Local(9), plan.Items[0].StartUtc);
        Assert.True(Assert.Single(plan.Events).AllDay);
    }

    [Fact]
    public void A_task_with_a_block_to_come_is_left_out_and_counted()
    {
        var id = Guid.NewGuid();
        var block = new CalendarEvent("A", Local(16), Local(17), Block: new CalendarEventBlock(Guid.NewGuid(), id));

        var plan = GetDayPlanQueryHandler.Build(Query(), Now, Madrid, [Task("A", id: id), Task("B")], Copy(block));

        Assert.Equal("B", Assert.Single(plan.Items).Task.Title);
        Assert.Equal(1, plan.AlreadyReserved);
    }

    [Fact]
    public void A_task_whose_block_is_over_comes_back()
    {
        var id = Guid.NewGuid();
        var block = new CalendarEvent("A", Local(9), Local(10), Block: new CalendarEventBlock(Guid.NewGuid(), id));

        var plan = GetDayPlanQueryHandler.Build(Query(), Local(11), Madrid, [Task("A", id: id)], Copy(block));

        Assert.Equal(Local(11), Assert.Single(plan.Items).StartUtc);
        Assert.Equal(0, plan.AlreadyReserved);
    }

    /// <summary>planificar-al-crear-tarea 1.4: la tarea vence el lunes 14 y se planifica ese día o el anterior.</summary>
    [Theory]
    [InlineData(14, 16, 17, true)]
    [InlineData(14, 23, 24, true)]
    [InlineData(16, 10, 11, false)]
    public void Time_on_another_day_counts_only_before_it_is_due(int day, int from, int to, bool reserved)
    {
        var id = Guid.NewGuid();
        var sunday = Monday14.AddDays(-1);
        var midnight = Local(0, day: new DateOnly(2026, 12, day));
        var block = new CalendarEvent("A", midnight.AddHours(from), midnight.AddHours(to), Block: new CalendarEventBlock(Guid.NewGuid(), id));

        var plan = GetDayPlanQueryHandler.Build(Query(date: sunday), Local(8, day: sunday), Madrid, [Task("A", id: id)], Copy(), [block]);

        Assert.Equal(reserved ? 0 : 1, plan.Items.Count);
        Assert.Equal(reserved ? 1 : 0, plan.AlreadyReserved);
        Assert.Empty(plan.Events);
    }

    [Fact]
    public void An_overdue_or_undated_task_only_counts_the_time_of_the_day()
    {
        var overdue = Task("Vencida");
        var undated = Task("Sin fecha");
        undated = undated with { Task = undated.Task with { DueDate = null } };
        var wednesday = Monday14.AddDays(2);
        var tuesday = Monday14.AddDays(1);
        CalendarEvent Block(PlanCandidate task) => new(
            task.Task.Title, Local(10, day: wednesday), Local(11, day: wednesday), Block: new CalendarEventBlock(Guid.NewGuid(), task.Task.Id));

        var plan = GetDayPlanQueryHandler.Build(
            Query(date: tuesday), Local(8, day: tuesday), Madrid, [overdue, undated], Copy(), [Block(overdue), Block(undated)]);

        Assert.Equal(2, plan.Items.Count);
        Assert.Equal(0, plan.AlreadyReserved);
    }

    [Fact]
    public void When_the_hours_are_over_everything_is_unplaced()
    {
        var plan = GetDayPlanQueryHandler.Build(Query(), Local(21), Madrid, [Task("A"), Task("B")], Copy());

        Assert.Empty(plan.Items);
        Assert.Equal(2, plan.Unplaced.Total);
    }

    // ---- Hábitos con hora (habitos-con-hora 1.5) ----

    private static Habit Gym(TimeOnly? start, DayOfWeek day = DayOfWeek.Monday)
        => Habit.Create(
            Synap.Shared.Domain.ValueObjects.Ids.UserId.CreateFromDatabase(Guid.NewGuid()), "Gimnasio", null, "green", [day],
            Monday14.AddDays(-7), start, start is null ? null : 60).Value;

    private static DayPlanView PlanAtSix(Habit habit, Guid? areaId = null)
        => GetDayPlanQueryHandler.Build(
            Query("18:00", "21:00") with { AreaId = areaId }, Now, Madrid, [Task("A")], Copy(), habits: [habit]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // también al planificar un solo ámbito
    public void A_timed_habit_takes_its_time_and_is_returned(bool withArea)
    {
        var plan = PlanAtSix(Gym(new TimeOnly(18, 0)), withArea ? Guid.NewGuid() : null);

        Assert.Equal(Local(19), Assert.Single(plan.Items).StartUtc);
        var habit = Assert.Single(plan.Habits);
        Assert.Equal(("Gimnasio", Local(18), Local(19)), (habit.Name, habit.StartUtc, habit.EndUtc));
    }

    [Fact]
    public void A_done_unscheduled_archived_or_untimed_habit_takes_no_time()
    {
        var done = Gym(new TimeOnly(18, 0));
        Assert.True(done.Check(Monday14, Monday14).IsSuccess);
        var archived = Gym(new TimeOnly(18, 0));
        archived.Archive(Now);

        foreach (var habit in new[] { done, archived, Gym(new TimeOnly(18, 0), DayOfWeek.Tuesday), Gym(null) })
        {
            var plan = PlanAtSix(habit);
            Assert.Equal(Local(18), Assert.Single(plan.Items).StartUtc);
            Assert.Empty(plan.Habits);
        }
    }

    [Fact]
    public void Without_a_calendar_it_still_plans_and_says_so()
    {
        var plan = GetDayPlanQueryHandler.Build(Query(), Now, Madrid, [Task("A")], new CalendarReadResult.NotConnected());

        Assert.Single(plan.Items);
        Assert.Null(plan.Calendar);
    }

    [Fact]
    public void A_stale_copy_is_used_and_marked()
    {
        var read = new CalendarReadResult.Ok(
            [new CalendarEvent("Reunión", Local(9), Local(10))], new CalendarCopyState(Now.AddDays(-1), false, SyncFailing: true));

        var plan = GetDayPlanQueryHandler.Build(Query(), Now, Madrid, [Task("A")], read);

        Assert.Equal(Local(10), plan.Items[0].StartUtc);
        Assert.True(plan.Calendar!.IsStale);
        Assert.Equal(Now.AddDays(-1), plan.Calendar.LastSyncedAt);
    }

    [Theory]
    [InlineData(2027, 3, 28)]
    [InlineData(2026, 10, 25)]
    public void On_a_clock_change_day_the_hours_are_still_the_wall_clock(int year, int month, int day)
    {
        var date = new DateOnly(year, month, day);

        var plan = GetDayPlanQueryHandler.Build(Query(date: date), Local(8, day: date.AddDays(-1)), Madrid, [Task("A")], Copy());

        Assert.Equal(new DateTime(year, month, day, 9, 0, 0), UserClock.ToLocal(plan.Items[0].StartUtc, Madrid));
    }

    [Fact]
    public void Only_today_and_tomorrow_can_be_planned()
    {
        // Las 23:30 UTC del 13 ya son el 14 en Madrid.
        var lateNight = new DateTime(2026, 12, 13, 23, 30, 0, DateTimeKind.Utc);

        Assert.Null(GetDayPlanQueryHandler.Check(Query(date: Monday14), lateNight, Madrid));
        Assert.Null(GetDayPlanQueryHandler.Check(Query(date: Monday14.AddDays(1)), lateNight, Madrid));
        Assert.Equal(GetDayPlanQueryHandler.BadDay, GetDayPlanQueryHandler.Check(Query(date: Monday14.AddDays(-1)), lateNight, Madrid));
        Assert.Equal(GetDayPlanQueryHandler.BadDay, GetDayPlanQueryHandler.Check(Query(date: Monday14.AddDays(2)), lateNight, Madrid));
    }

    [Fact]
    public void Bad_hours_are_rejected()
    {
        Assert.Equal(GetDayPlanQueryHandler.MissingData, GetDayPlanQueryHandler.Check(new GetDayPlanQuery(Monday14, null, null), Now, Madrid));
        Assert.Equal(GetDayPlanQueryHandler.BadHours, GetDayPlanQueryHandler.Check(Query("10:00", "10:00"), Now, Madrid));
        Assert.Equal(GetDayPlanQueryHandler.BadBreak, GetDayPlanQueryHandler.Check(Query(breakFrom: "14:00"), Now, Madrid));
        Assert.Equal(GetDayPlanQueryHandler.BadBreak, GetDayPlanQueryHandler.Check(Query(breakFrom: "15:00", breakTo: "14:00"), Now, Madrid));
        Assert.Equal(GetDayPlanQueryHandler.BadBreak, GetDayPlanQueryHandler.Check(Query("09:00", "14:30", "14:00", "15:00"), Now, Madrid));
        Assert.Null(GetDayPlanQueryHandler.Check(Query(breakFrom: "14:00", breakTo: "15:00"), Now, Madrid));
    }
}
