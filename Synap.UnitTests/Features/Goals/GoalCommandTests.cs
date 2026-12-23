using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Application.Features.Goals;
using Synap.Domain;
using Synap.UnitTests.Features.Kash;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Goals;

internal sealed class FakeGoalRepository(Guid owner) : IGoalRepository
{
    public List<Goal> Goals { get; } = [];
    public List<GoalTaskInfo> Tasks { get; } = [];

    public Task<Goal?> GetOwnedAsync(Guid goalId, Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(userId == owner ? Goals.FirstOrDefault(g => g.Id.Value == goalId) : null);

    public Task<IReadOnlyList<Goal>> ListByAreaAsync(Guid areaId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Goal>>([.. Goals.Where(g => g.AreaId.Value == areaId)]);

    public Task<IReadOnlyList<Goal>> ListKashLinkedAsync(Guid areaId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Goal>>([.. Goals.Where(g => g.AreaId.Value == areaId && g.KashGoalId is not null && g.AchievedAt is null)]);

    public Task<int> CountByAreaAsync(Guid areaId, CancellationToken cancellationToken = default)
        => Task.FromResult(Goals.Count(g => g.AreaId.Value == areaId));

    public Task<IReadOnlyList<GoalTaskInfo>> OwnedTasksAsync(
        Guid userId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<GoalTaskInfo>>(userId == owner ? [.. Tasks.Where(t => taskIds.Contains(t.Id))] : []);

    public Task<Goal?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Goals.FirstOrDefault(g => g.Id.Value == id));

    public void Add(Goal entity) => Goals.Add(entity);

    public Task CreateAsync(Goal entity, CancellationToken cancellationToken)
    {
        Goals.Add(entity);
        return Task.CompletedTask;
    }

    public void Update(Goal entity)
    {
    }

    public void Delete(Goal entity) => Goals.Remove(entity);
}

/// <summary>El árbol de un usuario: cada elemento con su padre y si está archivado.</summary>
internal sealed class FakeAreaTree(Guid owner) : IAreaReadRepository
{
    private readonly Dictionary<Guid, (Guid? Parent, bool Archived)> _areas = [];

    public Guid Add(Guid? parent = null, bool archived = false)
    {
        var id = Guid.NewGuid();
        _areas[id] = (parent, archived);
        return id;
    }

    private IEnumerable<Guid> Up(Guid? id)
    {
        for (; id is { } current && _areas.TryGetValue(current, out var area); id = area.Parent) yield return current;
    }

    public Task<AreaLineage?> LineageAsync(Guid userId, Guid areaId, CancellationToken cancellationToken = default)
    {
        var path = userId == owner ? Up(areaId).Reverse().ToList() : [];
        return Task.FromResult(path.Count == 0
            ? null
            : new AreaLineage([.. path.Select(id => new AreaCrumb(id, "x", null, null))], path.Any(id => _areas[id].Archived)));
    }

    public Task<bool> IsInSubtreeAsync(Guid areaId, Guid candidateId, CancellationToken cancellationToken = default)
        => Task.FromResult(Up(candidateId).Contains(areaId));

    public Task<IReadOnlyList<AreaNode>> TreeAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<ArchivedArea>> ArchivedAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<AreaNode>> ChildrenAsync(Guid userId, Guid areaId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>objetivos-en-ambitos 1.4 a 1.6 - specs/objetivos.</summary>
public class GoalCommandTests
{
    private static readonly Guid User = Guid.NewGuid();

    private readonly FakeGoalRepository _goals = new(User);
    private readonly FakeAreaTree _areas = new(User);
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly Guid _acme;
    private readonly Guid _web;
    private readonly Guid _other;

    public GoalCommandTests()
    {
        _acme = _areas.Add();
        _web = _areas.Add(_acme);
        _other = _areas.Add();
    }

    private GoalCommandHandlers Handlers(Guid? user = null) => new(_goals, _areas, new KashWorld().Goals(), _unitOfWork, new FakeUserContext(user ?? User));

    private Task<Result<Guid>> CreateAsync(Guid area, string title = "Lanzar", string measure = "tasks", GoalInput? input = null, Guid? user = null)
        => Handlers(user).Handle(new CreateGoalCommand(area, measure, input ?? new GoalInput(title)), CancellationToken.None);

    private Task<Result> LinkAsync(Guid goal, params Guid[] tasks)
        => Handlers().Handle(new UpdateGoalCommand(goal, new GoalInput("Lanzar", TaskIds: tasks)), CancellationToken.None);

    private async Task<IReadOnlyList<GoalDto>> ListAsync(Guid area)
        => (await new ListAreaGoalsQueryHandler(_goals, _areas, new FakeUserContext(User)).Handle(new ListAreaGoalsQuery(area), CancellationToken.None)).Value;

    private Guid Task_(Guid area, WorkTaskStatus status = WorkTaskStatus.Todo)
    {
        var task = new GoalTaskInfo(Guid.NewGuid(), "Tarea", status, area, "x");
        _goals.Tasks.Add(task);
        return task.Id;
    }

    [Fact]
    public async Task Create_saves_the_goal_with_its_tasks()
    {
        var task = Task_(_web, WorkTaskStatus.Done);

        var result = await CreateAsync(_acme, input: new GoalInput("Lanzar", TaskIds: [task, Task_(_acme)]));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, _unitOfWork.SaveCalls);
        var goal = Assert.Single(await ListAsync(_acme));
        Assert.Equal((50, 1, 2), (goal.Progress, goal.TasksDone, goal.TasksTotal));
        Assert.Empty(await ListAsync(_web));
    }

    [Fact]
    public async Task Create_is_rejected_in_a_foreign_or_archived_element_and_over_the_limit()
    {
        var underArchived = _areas.Add(_areas.Add(archived: true));

        Assert.Equal(Area.NotFound, (await CreateAsync(_acme, user: Guid.NewGuid())).Error);
        Assert.Equal(Area.ArchivedParent, (await CreateAsync(underArchived)).Error);

        for (var i = 0; i < Goal.MaxPerArea; i++) Assert.True((await CreateAsync(_acme, $"Objetivo {i}")).IsSuccess);
        Assert.Equal(Goal.TooMany, (await CreateAsync(_acme, "Uno más")).Error);
        Assert.True((await CreateAsync(_web)).IsSuccess);
    }

    [Fact]
    public async Task A_task_outside_the_subtree_a_foreign_one_or_a_missing_one_are_rejected_alike()
    {
        var goal = (await CreateAsync(_acme)).Value;
        var saves = _unitOfWork.SaveCalls;

        Assert.Equal(Goal.InvalidTasks, (await LinkAsync(goal, Task_(_acme), Task_(_other))).Error);
        Assert.Equal(Goal.InvalidTasks, (await LinkAsync(goal, Task_(_acme), Guid.NewGuid())).Error);
        Assert.Equal(saves, _unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task A_goal_rejected_for_its_tasks_is_not_created()
    {
        Assert.Equal(Goal.InvalidTasks, (await CreateAsync(_acme, input: new GoalInput("Lanzar", TaskIds: [Task_(_other)]))).Error);
        Assert.Empty(_goals.Goals);
    }

    [Fact]
    public async Task A_linked_task_moved_elsewhere_stays_linked()
    {
        var moved = Task_(_web, WorkTaskStatus.Done);
        var goal = (await CreateAsync(_acme, input: new GoalInput("Lanzar", TaskIds: [moved]))).Value;
        _goals.Tasks[0] = _goals.Tasks[0] with { AreaId = _other };

        Assert.True((await LinkAsync(goal, moved, Task_(_acme))).IsSuccess);
        Assert.Equal(2, Assert.Single(await ListAsync(_acme)).TasksTotal);
    }

    [Fact]
    public async Task Editing_without_task_ids_keeps_the_links()
    {
        var goal = (await CreateAsync(_acme, input: new GoalInput("Lanzar", TaskIds: [Task_(_acme)]))).Value;

        Assert.True((await Handlers().Handle(new UpdateGoalCommand(goal, new GoalInput("Lanzar ya")), CancellationToken.None)).IsSuccess);

        var dto = Assert.Single(await ListAsync(_acme));
        Assert.Equal(("Lanzar ya", 1), (dto.Title, dto.TasksTotal));
    }

    [Fact]
    public async Task The_value_changes_alone_and_achieving_does_not_depend_on_the_progress()
    {
        var goal = (await CreateAsync(_acme, measure: "value", input: new GoalInput("Ahorrar", TargetValue: 3000m, Unit: "€"))).Value;

        await Handlers().Handle(new SetGoalValueCommand(goal, 3000m), CancellationToken.None);
        var dto = Assert.Single(await ListAsync(_acme));
        Assert.Equal(100, dto.Progress);
        Assert.Null(dto.AchievedAt);

        await Handlers().Handle(new SetGoalValueCommand(goal, 2400m), CancellationToken.None);
        await Handlers().Handle(new SetGoalAchievedCommand(goal, true), CancellationToken.None);
        dto = Assert.Single(await ListAsync(_acme));
        Assert.Equal(80, dto.Progress);
        Assert.NotNull(dto.AchievedAt);

        await Handlers().Handle(new SetGoalAchievedCommand(goal, false), CancellationToken.None);
        Assert.Null(Assert.Single(await ListAsync(_acme)).AchievedAt);
    }

    [Fact]
    public async Task A_foreign_goal_does_not_exist()
    {
        var goal = (await CreateAsync(_acme)).Value;
        var stranger = Handlers(Guid.NewGuid());

        Assert.Equal(Goal.NotFound, (await stranger.Handle(new DeleteGoalCommand(goal), CancellationToken.None)).Error);
        Assert.Equal(Goal.NotFound, (await stranger.Handle(new SetGoalAchievedCommand(goal, true), CancellationToken.None)).Error);
        Assert.Single(_goals.Goals);

        Assert.True((await Handlers().Handle(new DeleteGoalCommand(goal), CancellationToken.None)).IsSuccess);
        Assert.Empty(_goals.Goals);
    }

    [Fact]
    public async Task Open_goals_go_first_by_date_and_achieved_ones_last_from_newest_to_oldest()
    {
        await CreateAsync(_acme, input: new GoalInput("Sin fecha"));
        await CreateAsync(_acme, input: new GoalInput("Marzo", TargetDate: new DateOnly(2027, 3, 1)));
        await CreateAsync(_acme, input: new GoalInput("Conseguido antes"));
        await CreateAsync(_acme, input: new GoalInput("Conseguido después"));
        await CreateAsync(_acme, input: new GoalInput("Enero", TargetDate: new DateOnly(2027, 1, 1)));
        _goals.Goals[2].Achieve(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        _goals.Goals[3].Achieve(new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(
            ["Enero", "Marzo", "Sin fecha", "Conseguido después", "Conseguido antes"],
            (await ListAsync(_acme)).Select(g => g.Title));
    }
}
