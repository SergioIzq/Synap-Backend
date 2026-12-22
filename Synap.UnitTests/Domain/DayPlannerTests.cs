using Synap.Domain;

namespace Synap.UnitTests.Domain;

/// <summary>planificar-mi-dia 1.3: specs/planificacion-del-dia «Cómo se colocan las tareas».</summary>
public class DayPlannerTests
{
    private static DateTime At(int hour, int minute = 0) => new(2026, 12, 14, hour, minute, 0, DateTimeKind.Utc);

    private static BusyTime Busy(DateTime start, DateTime end) => new(start, end);

    private static IReadOnlyList<DateTime?> Place(DateTime from, DateTime to, BusyTime[] busy, params int[] minutes)
        => DayPlanner.Place(from, to, busy, [.. minutes.Select(m => TimeSpan.FromMinutes(m))]);

    [Fact]
    public void Tasks_go_around_an_event_in_order()
        => Assert.Equal([At(9), At(11)], Place(At(9), At(14), [Busy(At(10), At(11))], 60, 60));

    [Fact]
    public void A_long_task_waits_for_a_big_enough_gap_and_a_short_one_uses_the_earlier()
        => Assert.Equal([At(11), At(9)], Place(At(9), At(13), [Busy(At(9, 30), At(11))], 60, 30));

    [Fact]
    public void It_starts_on_the_next_quarter()
        => Assert.Equal([At(10, 15)], Place(At(10, 7), At(18), [], 60));

    [Fact]
    public void It_also_starts_on_a_quarter_after_an_event_with_odd_minutes()
        => Assert.Equal([At(9, 45)], Place(At(9), At(12), [Busy(At(9), At(9, 40))], 30));

    [Fact]
    public void Seconds_count_as_a_started_quarter()
        => Assert.Equal([At(10, 15)], Place(At(10).AddSeconds(1), At(18), [], 60));

    [Fact]
    public void What_does_not_fit_leaves_room_for_the_rest()
        => Assert.Equal([null, At(9)], Place(At(9), At(11), [], 240, 60));

    [Fact]
    public void A_task_can_fill_the_gap_exactly()
        => Assert.Equal([At(9), null], Place(At(9), At(10), [], 60, 15));

    [Fact]
    public void Nothing_fits_when_the_hours_are_over()
        => Assert.Equal([null, null], Place(At(21), At(20), [], 15, 60));

    [Fact]
    public void Overlapping_and_nested_events_do_not_open_false_gaps()
        => Assert.Equal([At(13)], Place(At(9), At(15), [Busy(At(9), At(13)), Busy(At(10), At(11)), Busy(At(12), At(12, 30))], 60));

    [Fact]
    public void Events_outside_the_hours_only_count_where_they_overlap()
        => Assert.Equal([At(10)], Place(At(9), At(12), [Busy(At(6), At(10)), Busy(At(20), At(21))], 60));

    [Fact]
    public void An_event_without_duration_takes_no_time()
        => Assert.Equal([At(9)], Place(At(9), At(11), [Busy(At(10), At(10))], 120));
}
