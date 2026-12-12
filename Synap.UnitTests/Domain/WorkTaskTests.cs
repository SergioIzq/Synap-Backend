using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.UnitTests.Domain;

/// <summary>ambitos-y-tareas tarea 1.2: <see cref="WorkTask"/> y su checklist (specs/tareas).</summary>
public class WorkTaskTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
    private static readonly AreaId Area = AreaId.Create(Guid.NewGuid()).Value;
    private static readonly DateOnly Today = new(2026, 12, 3);

    private static WorkTask New(string? status = null) => WorkTask.Create(Area, "Entregar práctica 2", null, status, null, null).Value;

    [Fact]
    public void A_task_created_with_only_a_title_is_todo_medium_and_undated()
    {
        var task = New();

        Assert.Equal(WorkTaskStatus.Todo, task.Status);
        Assert.Equal(WorkTaskPriority.Medium, task.Priority);
        Assert.Null(task.DueDate);
        Assert.Null(task.CompletedAt);
        Assert.Empty(task.Checklist);
    }

    [Fact]
    public void A_task_keeps_its_due_date_and_priority()
    {
        var task = WorkTask.Create(Area, "Entregar práctica 2", "Con memoria", "todo", "high", new DateOnly(2026, 12, 15)).Value;

        Assert.Equal(new DateOnly(2026, 12, 15), task.DueDate);
        Assert.Equal(WorkTaskPriority.High, task.Priority);
        Assert.Equal("Con memoria", task.Description);
    }

    [Fact]
    public void A_past_due_date_is_accepted()
        => Assert.True(WorkTask.Create(Area, "Atrasada", null, null, null, new DateOnly(2020, 1, 1)).IsSuccess);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_blank_title_is_rejected(string? title)
        => Assert.Equal(WorkTask.EmptyTitle, WorkTask.Create(Area, title, null, null, null, null).Error);

    [Fact]
    public void Lengths_are_bounded()
    {
        Assert.Equal(WorkTask.TitleTooLong, WorkTask.Create(Area, new string('x', 201), null, null, null, null).Error);
        Assert.Equal(WorkTask.DescriptionTooLong, WorkTask.Create(Area, "Ok", new string('x', 10_001), null, null, null).Error);
    }

    [Fact]
    public void Unknown_status_or_priority_is_rejected()
    {
        Assert.Equal(WorkTask.InvalidStatus, WorkTask.Create(Area, "Ok", null, "blocked", null, null).Error);
        Assert.Equal(WorkTask.InvalidPriority, WorkTask.Create(Area, "Ok", null, null, "urgent", null).Error);
    }

    [Fact]
    public void Changing_the_status_leaves_everything_else_alone()
    {
        var task = WorkTask.Create(Area, "Enviar presupuesto", "desc", null, "high", new DateOnly(2026, 12, 20)).Value;

        var result = task.ChangeStatus("inProgress", Now, Today);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.JustCompleted);
        Assert.Equal(WorkTaskStatus.InProgress, task.Status);
        Assert.Equal("Enviar presupuesto", task.Title);
        Assert.Equal(WorkTaskPriority.High, task.Priority);
        Assert.Equal(new DateOnly(2026, 12, 20), task.DueDate);
    }

    [Fact]
    public void Completing_reports_the_transition_once_and_reopening_clears_the_moment()
    {
        var task = New();

        Assert.True(task.ChangeStatus("done", Now, Today).Value.JustCompleted);
        Assert.Equal(Now, task.CompletedAt);
        Assert.False(task.ChangeStatus("done", Now.AddHours(1), Today).Value.JustCompleted);
        Assert.Equal(Now, task.CompletedAt);

        Assert.False(task.ChangeStatus("todo", Now.AddHours(2), Today).Value.JustCompleted);
        Assert.Null(task.CompletedAt);
    }

    [Fact]
    public void An_edit_validates_like_creation()
    {
        var task = New();

        Assert.Equal(WorkTask.EmptyTitle, task.Edit(" ", null, null, null, null, null, Now, Today).Error);
        Assert.Equal("Entregar práctica 2", task.Title);
    }

    [Fact]
    public void The_checklist_reports_progress_and_never_changes_the_status()
    {
        var task = New("inProgress");
        var ids = Enumerable.Range(1, 5).Select(i => task.AddItem($"Paso {i}", Now).Value.Id.Value).ToList();

        foreach (var id in ids)
        {
            Assert.True(task.EditItem(id, null, true, Now).IsSuccess);
        }

        Assert.Equal(5, task.ChecklistDone);
        Assert.Equal(WorkTaskStatus.InProgress, task.Status);

        task.ChangeStatus("todo", Now, Today);
        Assert.Equal(5, task.ChecklistDone);
    }

    [Fact]
    public void Items_are_added_at_the_end_renamed_and_removed()
    {
        var task = New();
        var first = task.AddItem("Primero", Now).Value.Id.Value;
        var second = task.AddItem(" Segundo ", Now).Value.Id.Value;

        Assert.Equal(["Primero", "Segundo"], task.Checklist.Select(i => i.Text));

        Assert.True(task.EditItem(first, "Uno", null, Now).IsSuccess);
        Assert.Equal(ChecklistItem.EmptyText, task.EditItem(first, "", null, Now).Error);
        Assert.True(task.RemoveItem(second, Now).IsSuccess);
        Assert.Equal(["Uno"], task.Checklist.Select(i => i.Text));
        Assert.Equal(WorkTask.ItemNotFound, task.RemoveItem(second, Now).Error);
    }

    [Fact]
    public void An_item_text_is_bounded()
        => Assert.Equal(ChecklistItem.TextTooLong, New().AddItem(new string('x', 201), Now).Error);

    [Fact]
    public void A_checklist_holds_at_most_one_hundred_items()
    {
        var task = New();
        for (var i = 0; i < WorkTask.MaxChecklistItems; i++)
        {
            Assert.True(task.AddItem($"Paso {i}", Now).IsSuccess);
        }

        Assert.Equal(WorkTask.ChecklistFull, task.AddItem("Uno más", Now).Error);
    }

    /// <summary>crear-tarea-con-checklist tarea 1.1: la checklist inicial al crear (D1).</summary>
    [Fact]
    public void A_task_can_be_created_with_its_checklist_in_order_and_unchecked()
    {
        var task = WorkTask.Create(Area, "Preparar viaje", null, null, null, null, ["reservar hotel", "sacar billetes", "hacer maleta"]).Value;

        Assert.Equal(["reservar hotel", "sacar billetes", "hacer maleta"], task.Checklist.Select(i => i.Text));
        Assert.All(task.Checklist, i => Assert.False(i.Done));
        Assert.Equal(0, task.ChecklistDone);
        Assert.Equal(task.FechaCreacion, task.UpdatedAt);
    }

    [Fact]
    public void An_empty_initial_checklist_is_no_checklist()
        => Assert.Empty(WorkTask.Create(Area, "Ok", null, null, null, null, []).Value.Checklist);

    [Fact]
    public void An_initial_checklist_holds_at_most_one_hundred_items()
    {
        var hundred = Enumerable.Range(0, WorkTask.MaxChecklistItems).Select(i => $"Paso {i}").ToList();

        Assert.Equal(WorkTask.MaxChecklistItems, WorkTask.Create(Area, "Ok", null, null, null, null, hundred).Value.Checklist.Count);
        Assert.Equal(WorkTask.ChecklistFull, WorkTask.Create(Area, "Ok", null, null, null, null, [.. hundred, "Uno más"]).Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_initial_checklist_with_a_blank_item_is_rejected(string text)
        => Assert.Equal(ChecklistItem.EmptyText, WorkTask.Create(Area, "Ok", null, null, null, null, ["comprar", text]).Error);

    [Fact]
    public void An_initial_checklist_with_a_too_long_item_is_rejected()
        => Assert.Equal(ChecklistItem.TextTooLong, WorkTask.Create(Area, "Ok", null, null, null, null, [new string('x', 201)]).Error);

    [Fact]
    public void Reordering_rewrites_positions_from_zero()
    {
        var task = New();
        var a = task.AddItem("A", Now).Value.Id.Value;
        var b = task.AddItem("B", Now).Value.Id.Value;
        var c = task.AddItem("C", Now).Value.Id.Value;

        Assert.True(task.Reorder([c, a, b], Now).IsSuccess);

        Assert.Equal(["C", "A", "B"], task.Checklist.Select(i => i.Text));
        Assert.Equal([0, 1, 2], task.Checklist.Select(i => i.Position));
    }

    [Fact]
    public void A_reminder_cannot_be_linked_to_a_note_and_a_task()
    {
        var result = Reminder.Create(
            UserId.Create(Guid.NewGuid()).Value, "Doble", Now.AddDays(1), Now,
            NoteId.Create(Guid.NewGuid()).Value, taskId: WorkTaskId.Create(Guid.NewGuid()).Value);

        Assert.Equal(Reminder.NoteAndTask, result.Error);
    }

    [Fact]
    public void Cancelling_for_a_completed_task_stops_a_series_for_good()
    {
        var reminder = Reminder.Create(
            UserId.Create(Guid.NewGuid()).Value, "Semanal", Now.AddDays(1), Now, recurrence: "weekly:2",
            taskId: WorkTaskId.Create(Guid.NewGuid()).Value).Value;

        reminder.CancelForCompletedTask(Now);

        Assert.False(reminder.IsPending);
        Assert.False(reminder.IsRecurring);
        Assert.NotNull(reminder.DismissedAt);
    }

    [Fact]
    public void Reordering_rejects_incomplete_foreign_or_repeated_lists()
    {
        var task = New();
        var a = task.AddItem("A", Now).Value.Id.Value;
        var b = task.AddItem("B", Now).Value.Id.Value;

        Assert.Equal(WorkTask.InvalidOrder, task.Reorder([b], Now).Error);
        Assert.Equal(WorkTask.InvalidOrder, task.Reorder([b, Guid.NewGuid()], Now).Error);
        Assert.Equal(WorkTask.InvalidOrder, task.Reorder([b, b], Now).Error);
        Assert.Equal(WorkTask.InvalidOrder, task.Reorder([b, a, Guid.NewGuid()], Now).Error);
        Assert.Equal(["A", "B"], task.Checklist.Select(i => i.Text));
    }
}
