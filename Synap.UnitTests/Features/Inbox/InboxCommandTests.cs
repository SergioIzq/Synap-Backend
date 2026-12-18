using Synap.Application.Features.Inbox;
using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;
using Synap.UnitTests.Features.Capture;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Inbox;

/// <summary>bandeja-y-revision-semanal 1.7 - specs/bandeja «Procesar una entrada».</summary>
public class InboxCommandTests
{
    private static readonly Guid UserGuid = Guid.NewGuid();
    private static readonly Guid Casa = Guid.NewGuid();
    private static readonly Guid Trabajo = Guid.NewGuid();

    private readonly FakeNoteRepository _notes = new();
    private readonly FakeTaskRepository _tasks = new();
    private readonly FakeAreas _areas = new();

    public InboxCommandTests()
    {
        _areas.Add(Casa, "Casa");
        _areas.Add(Trabajo, "Trabajo");
    }

    private InboxCommandHandlers Handlers() => new(_notes, _tasks, _areas, new FakeUnitOfWork(), new FakeUserContext(UserGuid));

    private Note InboxNote(string content = "revisar contrato")
    {
        var note = Note.Create(UserId.CreateFromDatabase(UserGuid), NoteType.Text, null, content);
        note.PutInInbox(InboxOrigin.Atajo);
        return _notes.Add(note);
    }

    private WorkTask InboxTask()
    {
        var task = WorkTask.Create(AreaId.CreateFromDatabase(Casa), "Llamar al fontanero", null, null, null, null).Value;
        task.PutInInbox(InboxOrigin.Telegram);
        _tasks.Add(task);
        return task;
    }

    [Fact]
    public async Task Processing_takes_a_note_out_and_keeps_its_content()
    {
        var note = InboxNote();

        var result = await Handlers().Handle(new ProcessInboxEntryCommand(new InboxEntryRef("note", note.Id.Value)), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(note.InboxOrigin);
        Assert.Equal("revisar contrato", note.Content);
    }

    [Fact]
    public async Task An_entry_already_processed_is_not_found()
    {
        var note = InboxNote();
        note.LeaveInbox();

        var result = await Handlers().Handle(new ProcessInboxEntryCommand(new InboxEntryRef("note", note.Id.Value)), CancellationToken.None);

        Assert.Equal(InboxCommandHandlers.EntryNotFound, result.Error);
    }

    /// <summary>specs/bandeja «Bandeja ajena».</summary>
    [Fact]
    public async Task Another_users_note_is_not_found()
    {
        var foreign = Note.Create(UserId.CreateFromDatabase(Guid.NewGuid()), NoteType.Text, null, "ajena");
        foreign.PutInInbox(InboxOrigin.Telegram);
        _notes.Add(foreign);

        var result = await Handlers().Handle(new ProcessInboxEntryCommand(new InboxEntryRef("note", foreign.Id.Value)), CancellationToken.None);

        Assert.Equal(InboxCommandHandlers.EntryNotFound, result.Error);
        Assert.NotNull(foreign.InboxOrigin);
    }

    [Fact]
    public async Task Putting_a_note_in_an_element_or_none_takes_it_out()
    {
        var placed = InboxNote();
        var loose = InboxNote("otra");

        await Handlers().Handle(new SetInboxEntryAreaCommand(new InboxEntryRef("note", placed.Id.Value), Trabajo), CancellationToken.None);
        await Handlers().Handle(new SetInboxEntryAreaCommand(new InboxEntryRef("note", loose.Id.Value), null), CancellationToken.None);

        Assert.Equal(Trabajo, placed.AreaId!.Value.Value);
        Assert.Null(placed.InboxOrigin);
        Assert.Null(loose.AreaId);
        Assert.Null(loose.InboxOrigin);
    }

    [Fact]
    public async Task A_task_moves_to_another_element_and_needs_one()
    {
        var task = InboxTask();

        var withoutArea = await Handlers().Handle(new SetInboxEntryAreaCommand(new InboxEntryRef("task", task.Id.Value), null), CancellationToken.None);
        Assert.Equal(InboxCommandHandlers.TaskNeedsArea, withoutArea.Error);
        Assert.NotNull(task.InboxOrigin);

        await Handlers().Handle(new SetInboxEntryAreaCommand(new InboxEntryRef("task", task.Id.Value), Trabajo), CancellationToken.None);
        Assert.Equal(Trabajo, task.AreaId.Value);
        Assert.Null(task.InboxOrigin);
    }

    [Fact]
    public async Task An_unknown_element_is_refused_and_the_entry_stays()
    {
        var note = InboxNote();

        var result = await Handlers().Handle(new SetInboxEntryAreaCommand(new InboxEntryRef("note", note.Id.Value), Guid.NewGuid()), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.NotNull(note.InboxOrigin);
    }

    /// <summary>specs/bandeja «Convertir en tarea».</summary>
    [Fact]
    public async Task Converting_creates_a_task_outside_the_inbox_and_deletes_the_note()
    {
        var note = InboxNote();

        var result = await Handlers().Handle(new ConvertInboxNoteToTaskCommand(note.Id.Value, Trabajo), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(_notes.All);
        var task = Assert.Single(_tasks.All);
        Assert.Equal(result.Value, task.Id.Value);
        Assert.Equal("revisar contrato", task.Title);
        Assert.Equal(Trabajo, task.AreaId.Value);
        Assert.Null(task.InboxOrigin);
    }

    [Fact]
    public async Task An_unknown_kind_is_refused()
    {
        var result = await Handlers().Handle(new ProcessInboxEntryCommand(new InboxEntryRef("reminder", Guid.NewGuid())), CancellationToken.None);

        Assert.Equal(InboxCommandHandlers.InvalidKind, result.Error);
    }
}
