using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.UnitTests.Domain;

/// <summary>tareas-recurrentes tareas 1.1 a 1.3: la fecha siguiente y la ocurrencia que crea completar.</summary>
public class TaskRecurrenceTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
    private static readonly AreaId Area = AreaId.Create(Guid.NewGuid()).Value;

    // El lunes 14 de diciembre de 2026.
    private static readonly DateOnly Monday14 = new(2026, 12, 14);

    private static Recurrence Rule(string raw) => Recurrence.Parse(raw).Value;

    [Fact]
    public void Daily_moves_one_day()
        => Assert.Equal(new DateOnly(2026, 12, 15), Rule("daily").NextOnOrAfter(Monday14, Monday14));

    [Fact]
    public void Weekly_on_the_same_weekday_moves_a_whole_week()
        => Assert.Equal(new DateOnly(2026, 12, 21), Rule("weekly:0").NextOnOrAfter(Monday14, Monday14));

    [Fact]
    public void Weekly_on_another_weekday_moves_to_that_day()
        => Assert.Equal(new DateOnly(2026, 12, 18), Rule("weekly:4").NextOnOrAfter(Monday14, Monday14));

    [Fact]
    public void Monthly_on_the_28th_goes_to_the_next_28th()
    {
        var rule = Rule("monthly:28");

        Assert.Equal(new DateOnly(2027, 1, 28), rule.NextOnOrAfter(new DateOnly(2026, 12, 28), new DateOnly(2026, 12, 28)));
        Assert.Equal(new DateOnly(2027, 2, 28), rule.NextOnOrAfter(new DateOnly(2027, 1, 28), new DateOnly(2027, 1, 28)));
        Assert.Equal(new DateOnly(2026, 12, 28), rule.NextOnOrAfter(new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 3)));
    }

    [Fact]
    public void Completed_late_jumps_to_today_instead_of_the_day_after()
        => Assert.Equal(new DateOnly(2026, 12, 20), Rule("daily").NextOnOrAfter(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 20)));

    [Fact]
    public void Completed_late_weekly_lands_on_the_first_matching_day_from_today()
    {
        // Lunes 7 sin hacer, completada el miércoles 16: el siguiente lunes es el 21.
        Assert.Equal(new DateOnly(2026, 12, 21), Rule("weekly:0").NextOnOrAfter(new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 16)));

        // Completada el mismo lunes 14: hoy cuenta.
        Assert.Equal(Monday14, Rule("weekly:0").NextOnOrAfter(new DateOnly(2026, 12, 7), Monday14));
    }

    [Fact]
    public void A_weekly_task_keeps_its_recurrence()
    {
        var task = WorkTask.Create(Area, "Sacar la basura", null, null, null, Monday14, recurrence: "weekly:0").Value;

        Assert.Equal("weekly:0", task.Recurrence?.ToString());
    }

    [Fact]
    public void A_recurrence_without_due_date_is_rejected()
        => Assert.Equal(WorkTask.RecurrenceNeedsDueDate, WorkTask.Create(Area, "Regar", null, null, null, null, recurrence: "daily").Error);

    [Theory]
    [InlineData("monthly:31")]
    [InlineData("yearly")]
    public void An_invalid_recurrence_is_rejected(string raw)
        => Assert.Equal(Recurrence.Invalid, WorkTask.Create(Area, "Pagar", null, null, null, Monday14, recurrence: raw).Error);

    [Fact]
    public void Removing_the_due_date_removes_the_recurrence()
    {
        var task = WorkTask.Create(Area, "Regar", null, null, null, Monday14, recurrence: "daily").Value;

        // Tanto si la web la reenvía como si no.
        Assert.True(task.Edit("Regar", null, null, null, null, "daily", Now, Monday14).IsSuccess);
        Assert.Null(task.DueDate);
        Assert.Null(task.Recurrence);

        var other = WorkTask.Create(Area, "Regar", null, null, null, Monday14, recurrence: "daily").Value;
        Assert.True(other.Edit("Regar", null, null, null, null, null, Now, Monday14).IsSuccess);
        Assert.Null(other.Recurrence);
    }

    [Fact]
    public void A_new_recurrence_without_due_date_is_rejected_on_edit()
    {
        var task = WorkTask.Create(Area, "Regar", null, null, null, null).Value;

        Assert.Equal(WorkTask.RecurrenceNeedsDueDate, task.Edit("Regar", null, null, null, null, "daily", Now, Monday14).Error);
    }

    [Fact]
    public void Completing_a_weekly_task_creates_next_weeks()
    {
        var task = WorkTask.Create(Area, "Sacar la basura", "Contenedor gris", null, "high", Monday14, recurrence: "weekly:0").Value;

        var outcome = task.ChangeStatus("done", Now, Monday14).Value;

        Assert.True(outcome.JustCompleted);
        var next = Assert.IsType<WorkTask>(outcome.Next);
        Assert.NotEqual(task.Id, next.Id);
        Assert.Equal(new DateOnly(2026, 12, 21), next.DueDate);
        Assert.Equal(WorkTaskStatus.Todo, next.Status);
        Assert.Equal("Sacar la basura", next.Title);
        Assert.Equal("Contenedor gris", next.Description);
        Assert.Equal(WorkTaskPriority.High, next.Priority);
        Assert.Equal(task.AreaId, next.AreaId);
        Assert.Equal("weekly:0", next.Recurrence?.ToString());

        Assert.Equal(WorkTaskStatus.Done, task.Status);
        Assert.Null(task.Recurrence);
    }

    [Fact]
    public void The_next_occurrence_copies_the_checklist_unchecked()
    {
        var task = WorkTask.Create(
            Area, "Pagar facturas", null, null, null, new DateOnly(2026, 12, 5), ["luz", "agua", "internet"], "monthly:5").Value;
        foreach (var item in task.Checklist)
        {
            task.EditItem(item.Id.Value, null, true, Now);
        }

        var next = task.ChangeStatus("done", Now, Monday14).Value.Next!;

        Assert.Equal(["luz", "agua", "internet"], next.Checklist.Select(i => i.Text));
        Assert.All(next.Checklist, i => Assert.False(i.Done));
        Assert.Equal(new DateOnly(2027, 1, 5), next.DueDate);
        Assert.Equal(3, task.ChecklistDone);
    }

    [Fact]
    public void Reopening_and_completing_again_does_not_create_another()
    {
        var task = WorkTask.Create(Area, "Regar", null, null, null, Monday14, recurrence: "daily").Value;

        Assert.NotNull(task.ChangeStatus("done", Now, Monday14).Value.Next);
        Assert.Null(task.ChangeStatus("todo", Now, Monday14).Value.Next);

        var again = task.ChangeStatus("done", Now, Monday14).Value;
        Assert.True(again.JustCompleted);
        Assert.Null(again.Next);
    }

    [Fact]
    public void Completing_through_an_edit_also_creates_the_next()
    {
        var task = WorkTask.Create(Area, "Regar", null, null, null, Monday14, recurrence: "daily").Value;

        var outcome = task.Edit("Regar", null, "done", null, Monday14, "daily", Now, Monday14).Value;

        Assert.Equal(new DateOnly(2026, 12, 15), outcome.Next?.DueDate);
        Assert.Null(task.Recurrence);
    }

    [Fact]
    public void A_task_without_recurrence_creates_nothing()
        => Assert.Null(WorkTask.Create(Area, "Una vez", null, null, null, Monday14).Value.ChangeStatus("done", Now, Monday14).Value.Next);
}
