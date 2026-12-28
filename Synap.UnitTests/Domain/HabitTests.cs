using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.UnitTests.Domain;

/// <summary>habitos 1.1 y 1.2 - specs/habitos.</summary>
public class HabitTests
{
    private static readonly UserId User = UserId.CreateFromDatabase(Guid.NewGuid());
    // Lunes 14 de diciembre de 2026.
    private static readonly DateOnly Monday = new(2026, 12, 14);
    private static readonly DayOfWeek[] Gym = [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday];

    private static Habit Daily(DateOnly createdOn) => Habit.Create(User, "Leer", null, null, null, createdOn).Value;

    [Fact]
    public void A_habit_without_days_is_daily()
    {
        var habit = Daily(Monday);

        Assert.Equal(Habit.Daily, habit.DaysOfWeek);
        Assert.Equal(7, habit.Days.Count);
        Assert.True(habit.IsScheduled(Monday.AddDays(1)));
    }

    [Fact]
    public void A_habit_on_given_days_is_scheduled_only_those_days()
    {
        var habit = Habit.Create(User, "Gimnasio", "bolt", "green", Gym, Monday).Value;

        Assert.True(habit.IsScheduled(Monday));
        Assert.False(habit.IsScheduled(Monday.AddDays(1)));
        Assert.Equal(Gym, habit.Days);
    }

    [Theory]
    [InlineData("", "El nombre no puede estar vacío.")]
    [InlineData("   ", "El nombre no puede estar vacío.")]
    public void An_empty_name_is_rejected(string name, string message)
    {
        var result = Habit.Create(User, name, null, null, null, Monday);

        Assert.True(result.IsFailure);
        Assert.Equal(message, result.Error.Message);
    }

    [Fact]
    public void Invalid_input_is_rejected()
    {
        Assert.Equal(Habit.NameTooLong, Habit.Create(User, new string('x', 101), null, null, null, Monday).Error);
        Assert.Equal(Habit.NoDays, Habit.Create(User, "Leer", null, null, [], Monday).Error);
        Assert.Equal(Habit.InvalidColor, Habit.Create(User, "Leer", null, "fucsia", null, Monday).Error);
        Assert.Equal(Habit.InvalidIcon, Habit.Create(User, "Leer", "unicornio", null, null, Monday).Error);
    }

    [Fact]
    public void Changing_the_frequency_keeps_the_checks()
    {
        var habit = Daily(Monday);
        habit.Check(Monday.AddDays(1), Monday.AddDays(1));

        habit.Edit("Leer", null, null, Gym);

        Assert.True(habit.IsChecked(Monday.AddDays(1)));
    }

    [Fact]
    public void Checking_is_idempotent_and_unchecking_removes_the_day()
    {
        var habit = Daily(Monday);

        Assert.True(habit.Check(Monday, Monday).IsSuccess);
        Assert.True(habit.Check(Monday, Monday).IsSuccess);
        Assert.Single(habit.Checks);

        Assert.True(habit.Uncheck(Monday, Monday).IsSuccess);
        Assert.True(habit.Uncheck(Monday, Monday).IsSuccess);
        Assert.Empty(habit.Checks);
    }

    [Fact]
    public void Only_today_and_the_7_previous_days_can_be_marked()
    {
        var today = Monday.AddDays(10);
        var habit = Daily(Monday);

        Assert.True(habit.Check(today.AddDays(-7), today).IsSuccess);
        Assert.Equal(Habit.DayOutOfWindow, habit.Check(today.AddDays(-8), today).Error);
        Assert.Equal(Habit.DayOutOfWindow, habit.Check(today.AddDays(1), today).Error);
    }

    [Fact]
    public void Unscheduled_days_days_before_creation_and_archived_habits_are_rejected()
    {
        var gym = Habit.Create(User, "Gimnasio", null, null, Gym, Monday).Value;
        Assert.Equal(Habit.DayNotScheduled, gym.Check(Monday.AddDays(1), Monday.AddDays(1)).Error);

        var reading = Daily(Monday);
        Assert.Equal(Habit.BeforeCreation, reading.Check(Monday.AddDays(-1), Monday).Error);

        reading.Archive(DateTime.UtcNow);
        Assert.Equal(Habit.Archived, reading.Check(Monday, Monday).Error);

        reading.Restore();
        Assert.True(reading.Check(Monday, Monday).IsSuccess);
    }

    // ---- Hora y duración (habitos-con-hora 1.1) ----

    private static SergioIzq.Domain.Kernel.Abstractions.Results.Result<Habit> Timed(string? start, int? minutes)
        => Habit.Create(User, "Gimnasio", null, null, Gym, Monday, start is null ? null : TimeOnly.Parse(start), minutes);

    [Fact]
    public void The_hour_and_the_duration_go_together()
    {
        Assert.Equal(Habit.IncompleteTime, Timed("18:00", null).Error);
        Assert.Equal(Habit.IncompleteTime, Timed(null, 60).Error);
        Assert.Null(Timed(null, null).Value.StartTime);
        Assert.Equal((new TimeOnly(18, 0), 60), (Timed("18:00", 60).Value.StartTime, Timed("18:00", 60).Value.DurationMinutes));
    }

    [Theory]
    [InlineData(14, false)]
    [InlineData(15, true)]
    [InlineData(720, true)]
    [InlineData(721, false)]
    public void It_lasts_from_15_minutes_to_12_hours(int minutes, bool valid)
    {
        var result = Timed("08:00", minutes);

        Assert.Equal(valid, result.IsSuccess);
        if (!valid) Assert.Equal(Habit.BadDuration, result.Error);
    }

    [Fact]
    public void It_ends_the_same_day()
    {
        Assert.Equal(Habit.PastMidnight, Timed("23:30", 60).Error);
        Assert.True(Timed("23:00", 60).IsSuccess);
    }

    [Fact]
    public void The_hour_does_not_limit_marking_and_a_done_day_takes_no_time()
    {
        var habit = Timed("18:00", 60).Value;
        Assert.True(habit.TakesTimeOn(Monday));
        Assert.False(habit.TakesTimeOn(Monday.AddDays(1)));

        Assert.True(habit.Check(Monday, Monday).IsSuccess);
        Assert.False(habit.TakesTimeOn(Monday));
    }

    // ---- HabitStats (specs/habitos «Rachas y porcentaje de cumplimiento») ----

    private static IEnumerable<DateOnly> Days(DateOnly today, params int[] daysAgo) => daysAgo.Select(d => today.AddDays(-d));

    [Fact]
    public void Today_pending_does_not_break_the_streak()
    {
        var today = Monday.AddDays(20);

        var stats = HabitStats.Compute(Habit.Daily, Monday, Days(today, 1, 2, 3, 4, 5), today);

        Assert.Equal(5, stats.CurrentStreak);
        Assert.Equal(5, stats.BestStreak);
    }

    [Fact]
    public void A_missed_day_breaks_the_streak()
    {
        var today = Monday.AddDays(20);

        var stats = HabitStats.Compute(Habit.Daily, Monday, Days(today, 3, 2, 0), today);

        Assert.Equal(1, stats.CurrentStreak);
        Assert.Equal(2, stats.BestStreak);
    }

    [Fact]
    public void Unscheduled_days_do_not_break_the_streak()
    {
        var mask = (1 << (int)DayOfWeek.Monday) | (1 << (int)DayOfWeek.Wednesday) | (1 << (int)DayOfWeek.Friday);
        var sunday = Monday.AddDays(13);

        var stats = HabitStats.Compute(mask, Monday, [Monday.AddDays(7), Monday.AddDays(9), Monday.AddDays(11)], sunday);

        Assert.Equal(3, stats.CurrentStreak);
    }

    [Fact]
    public void The_rate_counts_scheduled_days_of_the_last_30()
    {
        // Lunes, miércoles y viernes durante 4 semanas: 12 días programados transcurridos.
        var mask = (1 << (int)DayOfWeek.Monday) | (1 << (int)DayOfWeek.Wednesday) | (1 << (int)DayOfWeek.Friday);
        var today = Monday.AddDays(27); // domingo
        var scheduled = Enumerable.Range(0, 28).Select(d => Monday.AddDays(d)).Where(d => Habit.IsScheduled(mask, d)).ToList();

        var stats = HabitStats.Compute(mask, Monday, scheduled.Take(9), today);

        Assert.Equal(12, scheduled.Count);
        Assert.Equal(75, stats.CompletionRate);
    }

    [Fact]
    public void A_habit_created_today_and_unchecked_has_no_stats()
    {
        var stats = HabitStats.Compute(Habit.Daily, Monday, [], Monday);

        Assert.Equal(0, stats.CurrentStreak);
        Assert.Equal(0, stats.BestStreak);
        Assert.Null(stats.CompletionRate);
    }

    [Fact]
    public void Checking_today_counts_in_streak_and_rate()
    {
        var stats = HabitStats.Compute(Habit.Daily, Monday, [Monday], Monday);

        Assert.Equal(1, stats.CurrentStreak);
        Assert.Equal(100, stats.CompletionRate);
    }
}
