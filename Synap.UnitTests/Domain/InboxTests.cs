using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.UnitTests.Domain;

/// <summary>bandeja-y-revision-semanal 1.1 - la marca de bandeja en notas y tareas.</summary>
public class InboxTests
{
    private static readonly AreaId Area = AreaId.CreateFromDatabase(Guid.NewGuid());

    [Fact]
    public void A_new_note_or_task_is_outside_the_inbox()
    {
        var note = Note.Create(UserId.CreateFromDatabase(Guid.NewGuid()), NoteType.Text, null, "texto");
        var task = WorkTask.Create(Area, "Tarea", null, null, null, null).Value;

        Assert.Null(note.InboxOrigin);
        Assert.Null(task.InboxOrigin);
    }

    /// <summary>specs/bandeja «Marcar como procesada»: no cambia nada más.</summary>
    [Fact]
    public void Entering_and_leaving_the_inbox_does_not_touch_the_note()
    {
        var note = Note.Create(UserId.CreateFromDatabase(Guid.NewGuid()), NoteType.Text, "t", "texto");
        var updatedAt = note.UpdatedAt;

        note.PutInInbox(InboxOrigin.Telegram);
        Assert.Equal(InboxOrigin.Telegram, note.InboxOrigin);

        note.LeaveInbox();
        Assert.Null(note.InboxOrigin);
        Assert.Equal(updatedAt, note.UpdatedAt);
        Assert.Equal("texto", note.Content);
    }

    [Fact]
    public void A_task_can_enter_and_leave_the_inbox()
    {
        var task = WorkTask.Create(Area, "Tarea", null, null, null, null).Value;

        task.PutInInbox(InboxOrigin.Atajo);
        Assert.Equal(InboxOrigin.Atajo, task.InboxOrigin);

        task.LeaveInbox();
        Assert.Null(task.InboxOrigin);
    }

    /// <summary>La siguiente ocurrencia de una tarea que se repite nace fuera de la bandeja.</summary>
    [Fact]
    public void The_next_occurrence_of_a_repeating_task_is_outside_the_inbox()
    {
        var today = new DateOnly(2026, 12, 18);
        var task = WorkTask.Create(Area, "Regar", null, null, null, today, recurrence: "daily").Value;
        task.PutInInbox(InboxOrigin.Telegram);

        var outcome = task.ChangeStatus("done", DateTime.UtcNow, today).Value;

        Assert.NotNull(outcome.Next);
        Assert.Null(outcome.Next!.InboxOrigin);
    }
}
