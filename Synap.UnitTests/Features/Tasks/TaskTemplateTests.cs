using Microsoft.EntityFrameworkCore;
using Synap.Application.Features.Tasks;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Shared.Domain.ValueObjects.Ids;
using Synap.UnitTests.Features.Capture;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Tasks;

internal sealed class FakeTaskTemplateRepository : ITaskTemplateRepository
{
    public List<TaskTemplate> All { get; } = [];

    public Task<TaskTemplate?> GetOwnedAsync(Guid templateId, Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(All.FirstOrDefault(t => t.Id.Value == templateId && t.UserId.Value == userId));

    public Task<IReadOnlyList<TaskTemplate>> ListByUserAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<TaskTemplate>>([.. All.Where(t => t.UserId.Value == userId)]);

    public Task<int> CountAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(All.Count(t => t.UserId.Value == userId));

    public Task<TaskTemplate?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(All.FirstOrDefault(t => t.Id.Value == id));

    public void Add(TaskTemplate entity) => All.Add(entity);

    public Task CreateAsync(TaskTemplate entity, CancellationToken cancellationToken)
    {
        All.Add(entity);
        return Task.CompletedTask;
    }

    public void Update(TaskTemplate entity)
    {
    }

    public void Delete(TaskTemplate entity) => All.Remove(entity);
}

/// <summary>plantillas-de-tareas 1.1 a 1.3 (specs/plantillas-tareas).</summary>
public class TaskTemplateTests
{
    private static readonly UserId User = UserId.CreateFromDatabase(Guid.NewGuid());
    private static readonly AreaId Lisbon = AreaId.CreateFromDatabase(Guid.NewGuid());

    private static TaskTemplate Template(params TaskTemplateItemInput[] tasks) => TaskTemplate.Create(User, "Viaje", tasks).Value;

    private static string Rejection(string? name, params TaskTemplateItemInput[] tasks)
    {
        var result = TaskTemplate.Create(User, name, tasks);
        Assert.True(result.IsFailure);
        return result.Error.Message;
    }

    [Fact]
    public void Keeps_the_tasks_in_order_with_clean_texts_and_default_values()
    {
        var template = TaskTemplate.Create(User, "  Viaje ", [
            new(" Reservar hotel ", "Céntrico", "high", [" buscar ", "pagar"], -30),
            new("Comprar guía"),
        ]).Value;

        Assert.Equal("Viaje", template.Name);
        Assert.Equal(["Reservar hotel", "Comprar guía"], template.Tasks.Select(t => t.Title));
        Assert.Equal(("Céntrico", "high", -30), (template.Tasks[0].Description, template.Tasks[0].Priority, template.Tasks[0].OffsetDays));
        Assert.Equal(["buscar", "pagar"], template.Tasks[0].Checklist);
        Assert.Equal((null, "medium", null), (template.Tasks[1].Description, template.Tasks[1].Priority, template.Tasks[1].OffsetDays));
        Assert.Empty(template.Tasks[1].Checklist);
    }

    [Fact]
    public void Rejects_a_bad_name_or_number_of_tasks()
    {
        TaskTemplateItemInput task = new("Volar");

        Assert.Equal(TaskTemplate.EmptyName.Message, Rejection("  ", task));
        Assert.Equal(TaskTemplate.NameTooLong.Message, Rejection(new string('a', 101), task));
        Assert.Equal(TaskTemplate.NoTasks.Message, Rejection("Viaje"));
        Assert.Equal(TaskTemplate.TooManyTasks.Message, Rejection("Viaje", [.. Enumerable.Repeat(task, 51)]));
        Assert.True(TaskTemplate.Create(User, new string('a', 100), [.. Enumerable.Repeat(task, 50)]).IsSuccess);
        Assert.True(TaskTemplate.Create(User, "Viaje", null).IsFailure);
    }

    [Fact]
    public void Says_which_task_is_wrong()
    {
        TaskTemplateItemInput ok = new("Volar");

        Assert.StartsWith("Tarea 3: El título", Rejection("Viaje", ok, ok, new(" ")));
        Assert.StartsWith("Tarea 1: La prioridad", Rejection("Viaje", new TaskTemplateItemInput("Volar", null, "urgente")));
        Assert.StartsWith("Tarea 2: ", Rejection("Viaje", ok, new("Volar", null, null, ["bien", " "])));
        Assert.StartsWith("Tarea 1: ", Rejection("Viaje", new TaskTemplateItemInput("Volar", null, null, [.. Enumerable.Repeat("paso", 101)])));
        Assert.StartsWith("Tarea 2: ", Rejection("Viaje", ok, null!));
    }

    [Theory]
    [InlineData(-366, false)]
    [InlineData(-365, true)]
    [InlineData(365, true)]
    [InlineData(366, false)]
    public void The_offset_is_at_most_a_year(int days, bool valid)
        => Assert.Equal(valid, TaskTemplate.Create(User, "Viaje", [new("Volar", OffsetDays: days)]).IsSuccess);

    [Fact]
    public void A_rejected_edit_changes_nothing()
    {
        var template = Template(new TaskTemplateItemInput("Volar"));

        Assert.True(template.Edit("Otro", [new("Bien"), new("")], DateTime.UtcNow).IsFailure);

        Assert.Equal("Viaje", template.Name);
        Assert.Equal("Volar", Assert.Single(template.Tasks).Title);
    }

    [Fact]
    public void Builds_normal_tasks_with_the_dates_around_the_chosen_one()
    {
        var template = Template(
            new("Hacer la maleta", "Poca cosa", "high", ["ropa", "cargador"], -1), new("Volar", OffsetDays: 0),
            new("Deshacer la maleta", OffsetDays: 1), new("Comprar guía"));

        var tasks = template.BuildTasks(Lisbon, new DateOnly(2026, 12, 31)).Value;

        Assert.Equal(
            [new DateOnly(2026, 12, 30), new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 1), null],
            tasks.Select(t => t.DueDate));
        Assert.All(tasks, t => Assert.Equal((Lisbon, WorkTaskStatus.Todo), (t.AreaId, t.Status)));
        Assert.Equal(("Poca cosa", WorkTaskPriority.High), (tasks[0].Description, tasks[0].Priority));
        Assert.Equal([("ropa", false), ("cargador", false)], tasks[0].Checklist.Select(i => (i.Text, i.Done)));
    }

    [Fact]
    public void Rejects_dates_out_of_range()
    {
        var template = Template(new TaskTemplateItemInput("Volar", OffsetDays: 365));

        Assert.True(template.BuildTasks(Lisbon, default).IsFailure);
        Assert.True(template.BuildTasks(Lisbon, DateOnly.MaxValue).IsFailure);
        Assert.True(template.BuildTasks(Lisbon, TaskTemplate.MaxDate).IsSuccess);
    }

    [Fact]
    public void The_tasks_survive_the_jsonb_and_only_a_real_change_is_saved()
    {
        using var context = new SynapDbContext(
            new DbContextOptionsBuilder<SynapDbContext>().UseNpgsql("Host=localhost;Database=no_connection").Options);
        var property = context.Model.FindEntityType(typeof(TaskTemplate))!.FindProperty(nameof(TaskTemplate.Tasks))!;
        var converter = property.GetValueConverter()!;
        TaskTemplateItemInput[] tasks = [new("Reservar «hotel»", "Línea 1\nLínea 2", "low", ["año", "señal"], -30), new("Comprar guía")];
        var template = Template(tasks);

        var back = (IReadOnlyList<TaskTemplateItem>)converter.ConvertFromProvider(converter.ConvertToProvider(template.Tasks))!;

        Assert.Equivalent(template.Tasks, back, strict: true);
        Assert.True(property.GetValueComparer().Equals(template.Tasks, back));

        context.Attach(template);
        template.Edit("Viaje", [tasks[1], tasks[0]], template.UpdatedAt);
        context.ChangeTracker.DetectChanges();
        Assert.True(context.Entry(template).Property(t => t.Tasks).IsModified);
        Assert.False(context.Entry(template).Property(t => t.Name).IsModified);
    }
}

/// <summary>plantillas-de-tareas 1.4 y 1.5 (specs/plantillas-tareas).</summary>
public class TaskTemplateHandlerTests
{
    private static readonly Guid Mine = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly DateOnly Date = new(2027, 3, 10);

    private readonly FakeTaskTemplateRepository _templates = new();
    private readonly FakeTaskRepository _tasks = new();
    private readonly FakeAreas _areas = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly Guid _lisbon = Guid.NewGuid();

    public TaskTemplateHandlerTests() => _areas.Add(_lisbon, "Lisboa");

    private TaskTemplateCommandHandlers Handlers(Guid? user = null)
        => new(_templates, _tasks, _areas, _unitOfWork, new FakeUserContext(user ?? Mine));

    private async Task<Guid> CreateAsync(string name, params TaskTemplateItemInput[] tasks)
        => (await Handlers().Handle(new CreateTaskTemplateCommand(new(name, tasks)), CancellationToken.None)).Value.Id;

    private Task<SergioIzq.Domain.Kernel.Abstractions.Results.Result<AppliedTemplate>> ApplyAsync(Guid template, Guid? area = null, DateOnly? date = null, Guid? user = null)
        => Handlers(user).Handle(new ApplyTaskTemplateCommand(template, area ?? _lisbon, date ?? Date), CancellationToken.None);

    [Fact]
    public async Task Lists_only_mine_by_name()
    {
        await CreateAsync("viaje", new TaskTemplateItemInput("Volar"));
        await CreateAsync("Ámbito nuevo", new TaskTemplateItemInput("Empezar"));
        await CreateAsync("Cliente", new TaskTemplateItemInput("Contrato"));
        await Handlers(Other).Handle(new CreateTaskTemplateCommand(new("Ajena", [new("X")])), CancellationToken.None);

        var list = await new ListTaskTemplatesQueryHandler(_templates, new FakeUserContext(Mine)).Handle(new(), CancellationToken.None);

        Assert.Equal(["Ámbito nuevo", "Cliente", "viaje"], list.Value.Select(t => t.Name));
    }

    [Fact]
    public async Task The_51st_template_is_rejected()
    {
        for (var i = 0; i < TaskTemplate.MaxPerUser; i++) await CreateAsync($"P{i}", new TaskTemplateItemInput("X"));

        var result = await Handlers().Handle(new CreateTaskTemplateCommand(new("Una más", [new("X")])), CancellationToken.None);

        Assert.Equal(TaskTemplate.TooMany.Message, result.Error.Message);
        Assert.Equal(TaskTemplate.MaxPerUser, _templates.All.Count);
    }

    [Fact]
    public async Task Applying_creates_every_task_in_one_save_and_can_be_repeated()
    {
        var trip = await CreateAsync("Viaje", new("Hacer la maleta", OffsetDays: -1), new("Comprar guía"));
        var saves = _unitOfWork.SaveCalls;

        Assert.Equal(2, (await ApplyAsync(trip)).Value.Created);
        Assert.Equal(saves + 1, _unitOfWork.SaveCalls);
        Assert.Equal([new DateOnly(2027, 3, 9), null], _tasks.All.Select(t => t.DueDate));

        await ApplyAsync(trip);
        Assert.Equal(4, _tasks.All.Count);
    }

    [Fact]
    public async Task Tasks_do_not_follow_the_template()
    {
        var trip = await CreateAsync("Viaje", new TaskTemplateItemInput("Volar"));
        await ApplyAsync(trip);

        await Handlers().Handle(new UpdateTaskTemplateCommand(trip, new("Viaje", [new("Navegar")])), CancellationToken.None);
        await Handlers().Handle(new DeleteTaskTemplateCommand(trip), CancellationToken.None);

        Assert.Empty(_templates.All);
        Assert.Equal("Volar", Assert.Single(_tasks.All).Title);
    }

    [Fact]
    public async Task Nothing_is_created_without_a_valid_element_and_date()
    {
        var trip = await CreateAsync("Viaje", new TaskTemplateItemInput("Volar"));
        var archived = Guid.NewGuid();
        _areas.Add(archived, "Viejo", archived: true);

        Assert.Equal(Area.ArchivedParent.Message, (await ApplyAsync(trip, archived)).Error.Message);
        Assert.Equal(Area.NotFound.Message, (await ApplyAsync(trip, Guid.NewGuid())).Error.Message);
        var noDate = await Handlers().Handle(new ApplyTaskTemplateCommand(trip, _lisbon, null), CancellationToken.None);
        Assert.Equal(TaskTemplate.InvalidDate.Message, noDate.Error.Message);
        Assert.Empty(_tasks.All);
    }

    [Fact]
    public async Task Another_users_template_does_not_exist()
    {
        var trip = await CreateAsync("Viaje", new TaskTemplateItemInput("Volar"));

        Assert.Equal(TaskTemplate.NotFound.Message, (await ApplyAsync(trip, user: Other)).Error.Message);
        Assert.True((await Handlers(Other).Handle(new UpdateTaskTemplateCommand(trip, new("Mía", [new("X")])), CancellationToken.None)).IsFailure);
        Assert.True((await Handlers(Other).Handle(new DeleteTaskTemplateCommand(trip), CancellationToken.None)).IsFailure);
        Assert.Equal("Viaje", Assert.Single(_templates.All).Name);
        Assert.Empty(_tasks.All);
    }
}
