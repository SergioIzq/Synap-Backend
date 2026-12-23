using Synap.Application.Features.Assistant.Agent;
using Synap.Domain;
using Synap.UnitTests.Features.Settings;
using System.Text.Json;

namespace Synap.UnitTests.Features.Assistant;

/// <summary>asistente-tareas-y-plan 2.5: una tarea anunciada tiene que existir.</summary>
public class AgentTaskClaimTests
{
    private static readonly AssistantAction TaskDone = new(AssistantActionType.TaskCreated, Title: "Demo") { TaskId = Guid.NewGuid() };
    private static readonly AssistantAction TasksRead = new(AssistantActionType.TasksRead, Text: "hoy");
    private static readonly AssistantAction DayPlanned = new(AssistantActionType.DayPlanned, Text: "mañana");
    private static readonly AssistantAction NoteDone = new(AssistantActionType.NoteCreated, Guid.NewGuid(), "Nota");

    private static UnbackedSignals Of(string question, string answer, params AssistantAction[] actions)
        => AgentClaimSignals.Unbacked(question, answer, actions);

    [Theory]
    [InlineData("He creado la tarea «Preparar la demo» en Montrel para el viernes.")]
    [InlineData("Tarea creada en Casa.")]
    [InlineData("He añadido una tarea a Montrel.")]
    [InlineData("I've added the task.")]
    public void An_announced_task_needs_a_created_one(string answer)
    {
        Assert.True(Of("¿qué tal?", answer).InAnswer);
        Assert.True(Of("¿qué tal?", answer, TasksRead, DayPlanned).InAnswer);
        Assert.True(Of("¿qué tal?", answer, NoteDone).InAnswer);
        Assert.False(Of("¿qué tal?", answer, TaskDone).InAnswer);
    }

    [Theory]
    [InlineData("He marcado la tarea como hecha.")]
    [InlineData("La tarea ya está completada.")]
    [InlineData("He movido la tarea al viernes.")]
    [InlineData("I've marked it as done.")]
    public void Changing_a_task_is_never_backed(string answer) => Assert.True(Of("¿qué tal?", answer, TaskDone).InAnswer);

    [Theory]
    [InlineData("Crea una tarea en Montrel")]
    [InlineData("ponme una tarea para el viernes")]
    public void Asking_for_a_task_is_a_request(string question)
    {
        Assert.True(Of(question, "¿En qué ámbito?").InQuestion);
        Assert.False(Of(question, "Lista.", TaskDone).InQuestion);
    }

    [Theory]
    [InlineData("Tienes tres tareas pendientes: la primera está vencida.")]
    [InlineData("De 9:00 a 10:00, el informe. No he reservado nada.")]
    public void Reading_and_planning_claim_nothing(string answer) => Assert.False(Of("¿qué tengo hoy?", answer, TasksRead, DayPlanned).Any);

    [Fact]
    public void A_reminder_about_a_task_does_not_need_a_new_task()
        => Assert.False(Of("¿qué tal?", "He puesto un recordatorio para la tarea.", new AssistantAction(AssistantActionType.ReminderCreated, Text: "x")).InAnswer);

    [Fact]
    public async Task A_task_announced_after_only_reading_is_not_delivered_as_true()
    {
        var ai = new FakeAiServiceClient();
        var agent = new AssistantAgent(
            ai, new TaskSender(new FakeAreaNodes()), new NotesView(new FakeNoteRepository()), new Briefing.FakeCalendarReader(), new Journal.FakeJournalRepository(),
            new FakeAreaNodes(), new FakePendingTasks(), new Kash.KashWorld().Finances(), new RecordingLogger<AssistantAgent>());
        ai.Steps.Enqueue(new AgentStepResult(AgentStepStatus.Ok, null, [new AgentToolCall("c1", AgentTools.ListTasks, JsonSerializer.SerializeToElement(new { }))]));
        ai.Steps.Enqueue(new AgentStepResult(AgentStepStatus.Ok, "He creado la tarea.", []));
        ai.Steps.Enqueue(new AgentStepResult(AgentStepStatus.Ok, "YES", []));
        ai.Steps.Enqueue(new AgentStepResult(AgentStepStatus.Ok, "Ya está creada.", []));

        var outcome = await agent.RunAsync(Guid.NewGuid(), "crea la tarea", [], [], "gsk_me", "capable/model", default);

        Assert.Equal(AgentClaimGuard.CouldNotDoItMessage, outcome.Answer!.Answer);
        Assert.Contains("tareas", outcome.Answer.Answer);
    }

    [Fact]
    public void What_was_done_is_named()
    {
        Assert.Contains("task created", AgentClaimGuard.ClassifierQuestion("x", [TaskDone]));
        Assert.Equal("Aclaración: lo único que he hecho es crear una tarea.", AgentClaimGuard.Clarification([TaskDone]));
    }
}
