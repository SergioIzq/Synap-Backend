using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.UnitTests.Domain;

/// <summary>objetivos-en-ambitos 1.1 y 1.2 - specs/objetivos.</summary>
public class GoalTests
{
    private static readonly AreaId Area = AreaId.CreateFromDatabase(Guid.NewGuid());
    private static readonly DateTime Now = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);

    private static Goal ByTasks() => Goal.Create(Area, "tasks", "Aprobar", null, null, null, null, null).Value;

    private static Goal ByValue(decimal? start = null, decimal? target = 3000m)
        => Goal.Create(Area, "value", "Ahorrar", null, null, start, target, " € ").Value;

    [Fact]
    public void A_goal_by_tasks_starts_open_and_without_tasks_or_values()
    {
        var goal = Goal.Create(Area, "tasks", "  Aprobar  ", " ", new DateOnly(2027, 1, 20), 1m, 2m, "kg").Value;

        Assert.Equal("Aprobar", goal.Title);
        Assert.Null(goal.Description);
        Assert.Equal(new DateOnly(2027, 1, 20), goal.TargetDate);
        Assert.Null(goal.AchievedAt);
        Assert.Empty(goal.Tasks);
        Assert.Null(goal.TargetValue);
        Assert.Null(goal.Unit);
    }

    [Fact]
    public void A_goal_by_value_starts_at_its_start_value()
    {
        Assert.Equal((0m, 0m, 3000m, "€"), (ByValue().StartValue, ByValue().CurrentValue, ByValue().TargetValue, ByValue().Unit));
        Assert.Equal(80m, ByValue(80m, 75m).CurrentValue);
    }

    [Fact]
    public void Invalid_input_is_rejected()
    {
        static object Error(string? measure, string? title, string? description = null, decimal? start = null, decimal? target = 10m, string? unit = null)
            => Goal.Create(Area, measure, title, description, null, start, target, unit).Error;

        Assert.Equal(Goal.InvalidMeasure, Error("habits", "x"));
        Assert.Equal(Goal.InvalidMeasure, Error(null, "x"));
        Assert.Equal(Goal.EmptyTitle, Error("tasks", "   "));
        Assert.Equal(Goal.TitleTooLong, Error("tasks", new string('x', 201)));
        Assert.Equal(Goal.DescriptionTooLong, Error("tasks", "x", new string('x', 2001)));
        Assert.Equal(Goal.MissingTarget, Error("value", "x", target: null));
        Assert.Equal(Goal.TargetEqualsStart, Error("value", "x", target: 0m));
        Assert.Equal(Goal.InvalidValue, Error("value", "x", target: 1.005m));
        Assert.Equal(Goal.InvalidValue, Error("value", "x", start: -1_000_000_000m));
        Assert.Equal(Goal.UnitTooLong, Error("value", "x", unit: new string('x', 21)));
    }

    [Fact]
    public void Editing_keeps_the_current_value_and_an_invalid_edit_changes_nothing()
    {
        var goal = ByValue();
        goal.SetValue(750.25m);

        Assert.True(goal.Edit("Ahorrar más", null, null, 100m, 5000m, "€").IsSuccess);
        Assert.Equal((100m, 750.25m, 5000m), (goal.StartValue, goal.CurrentValue, goal.TargetValue));

        Assert.Equal(Goal.TargetEqualsStart, goal.Edit("Otro", null, null, 5m, 5m, null).Error);
        Assert.Equal(("Ahorrar más", 5000m), (goal.Title, goal.TargetValue));
    }

    [Fact]
    public void The_value_admits_negatives_but_not_more_than_two_decimals()
    {
        var goal = ByValue();

        Assert.True(goal.SetValue(-12.5m).IsSuccess);
        Assert.Equal(Goal.InvalidValue, goal.SetValue(1.234m).Error);
        Assert.Equal(Goal.MissingValue, goal.SetValue(null).Error);
        Assert.Equal(-12.5m, goal.CurrentValue);
    }

    [Fact]
    public void Each_measure_rejects_the_operation_of_the_other()
    {
        Assert.Equal(Goal.NotByValue, ByTasks().SetValue(1m).Error);
        Assert.Equal(Goal.NotByTasks, ByValue().SetTasks([Guid.NewGuid()]).Error);
    }

    [Fact]
    public void Setting_the_tasks_replaces_the_whole_set_and_keeps_the_links_that_stay()
    {
        var goal = ByTasks();
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        goal.SetTasks([a, b, b]);
        var linkOfB = goal.Tasks.Single(t => t.TaskId.Value == b);

        Assert.True(goal.SetTasks([b, c]).IsSuccess);

        Assert.Equal(new[] { b, c }.Order(), goal.Tasks.Select(t => t.TaskId.Value).Order());
        Assert.Same(linkOfB, goal.Tasks.Single(t => t.TaskId.Value == b));
        Assert.Equal(Goal.TooManyTasks, goal.SetTasks([.. Enumerable.Range(0, 201).Select(_ => Guid.NewGuid())]).Error);
        Assert.Equal(2, goal.Tasks.Count);
    }

    [Fact]
    public void Achieving_is_idempotent_and_can_be_undone()
    {
        var goal = ByTasks();
        goal.Achieve(Now);
        goal.Achieve(Now.AddDays(1));
        Assert.Equal(Now, goal.AchievedAt);

        goal.Reopen();
        Assert.Null(goal.AchievedAt);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 3, 33)]
    [InlineData(2, 3, 66)]
    [InlineData(199, 200, 99)]
    [InlineData(3, 3, 100)]
    public void Progress_by_tasks(int done, int total, int expected) => Assert.Equal(expected, GoalProgress.FromTasks(done, total));

    [Theory]
    [InlineData(0, 750, 3000, 25)]
    [InlineData(80, 78, 75, 40)]
    [InlineData(0, 2999.99, 3000, 99)]
    [InlineData(0, 4000, 3000, 100)]
    [InlineData(80, 82, 75, 0)]
    [InlineData(-10, 0, 10, 50)]
    public void Progress_by_value(double start, double current, double target, int expected)
        => Assert.Equal(expected, GoalProgress.FromValue((decimal)start, (decimal)current, (decimal)target));
}
