using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Application.Features.Goals;
using Synap.Application.Features.Kash;
using Synap.Domain;
using Synap.UnitTests.Features.Kash;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Goals;

/// <summary>objetivos-con-ahorro-kash 1.1 a 1.4 - specs/objetivos.</summary>
public class KashGoalTests
{
    private static readonly Guid User = Guid.NewGuid();
    private static readonly KashAhorro Japan = new(Guid.NewGuid(), 3000m, 750m, "Japón", new DateTime(2027, 4, 1));

    private readonly FakeGoalRepository _goals = new(User);
    private readonly FakeAreaTree _areas = new(User);
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly KashWorld _kash = new();
    private readonly Guid _trip;

    public KashGoalTests()
    {
        _trip = _areas.Add();
        _kash.Connect(User);
        _kash.Saves(Japan);
    }

    private GoalCommandHandlers Handlers(Guid? user = null)
        => new(_goals, _areas, _kash.Goals(), _unitOfWork, new FakeUserContext(user ?? User));

    private Task<Result<Guid>> CreateAsync(Guid? kashGoal, Guid? area = null, string measure = "value", decimal? target = null)
        => Handlers().Handle(
            new CreateGoalCommand(area ?? _trip, measure, new GoalInput("Viaje", TargetValue: target, KashGoalId: kashGoal)), CancellationToken.None);

    private Task<Result> UpdateAsync(Guid goal, GoalInput input, Guid? user = null)
        => Handlers(user).Handle(new UpdateGoalCommand(goal, input), CancellationToken.None);

    private async Task<Result<KashGoalsSyncResponse>> SyncAsync(Guid? user = null)
        => await new SyncAreaKashGoalsCommandHandler(_goals, _areas, _kash.Goals(), _unitOfWork, new FakeUserContext(user ?? User))
            .Handle(new SyncAreaKashGoalsCommand(_trip), CancellationToken.None);

    private async Task<GoalDto> OnlyAsync()
        => Assert.Single((await new ListAreaGoalsQueryHandler(_goals, _areas, new FakeUserContext(User))
            .Handle(new ListAreaGoalsQuery(_trip), CancellationToken.None)).Value);

    private async Task<KashGoalOptionsResponse> OptionsAsync(Guid? user = null)
        => (await new ListKashGoalsQueryHandler(_kash.Goals(), new FakeUserContext(user ?? User))
            .Handle(new ListKashGoalsQuery(), CancellationToken.None)).Value;

    [Fact]
    public async Task The_options_carry_name_amounts_and_day()
    {
        var response = await OptionsAsync();

        Assert.Equal("ok", response.Status);
        Assert.Equal(new KashGoalOption(Japan.Id, "Japón", 750m, 3000m, new DateOnly(2027, 4, 1)), Assert.Single(response.Goals));

        _kash.Saves();
        Assert.Equal(("ok", 0), ((await OptionsAsync()).Status, (await OptionsAsync()).Goals.Count));
    }

    [Fact]
    public async Task Without_goals_to_offer_the_options_say_why()
    {
        Assert.Equal("not_connected", (await OptionsAsync(Guid.NewGuid())).Status);
        Assert.Equal(0, _kash.Client.GoalCalls);

        _kash.Client.Goals = new KashReadResult.Unavailable("HTTP 500");
        Assert.Equal("unavailable", (await OptionsAsync()).Status);

        _kash.Client.Goals = new KashReadResult.TokenRejected();
        Assert.Equal("needs_reconnect", (await OptionsAsync()).Status);
        Assert.True(_kash.Connections.Marked(User));
    }

    [Fact]
    public async Task Creating_from_kash_takes_its_amounts()
    {
        Assert.True((await CreateAsync(Japan.Id, target: 9m)).IsSuccess);

        var goal = await OnlyAsync();
        Assert.Equal((0m, 750m, 3000m, "€", 25), (goal.StartValue, goal.CurrentValue, goal.TargetValue, goal.Unit, goal.Progress));
        Assert.Equal((Japan.Id, "Viaje"), (goal.KashGoalId, goal.Title));
        Assert.Equal(DateTimeKind.Utc, goal.KashSyncedAt!.Value.Kind);
    }

    [Fact]
    public async Task Linking_an_existing_goal_keeps_its_own_fields()
    {
        var id = (await CreateAsync(null, target: 2000m)).Value;

        var linked = await UpdateAsync(id, new GoalInput("Viaje", "Con Ana", new DateOnly(2027, 5, 1), KashGoalId: Japan.Id));

        Assert.True(linked.IsSuccess);
        var goal = await OnlyAsync();
        Assert.Equal((750m, 3000m), (goal.CurrentValue, goal.TargetValue));
        Assert.Equal(("Viaje", "Con Ana", new DateOnly(2027, 5, 1)), (goal.Title, goal.Description, goal.TargetDate));
    }

    [Fact]
    public async Task Nothing_is_saved_when_it_cannot_be_linked()
    {
        var byTasks = (await CreateAsync(null, measure: "tasks")).Value;
        var saves = _unitOfWork.SaveCalls;

        Assert.Equal(KashGoalsReader.GoalNotFound, (await CreateAsync(Guid.NewGuid())).Error);
        Assert.Equal(Area.ArchivedParent, (await CreateAsync(Japan.Id, _areas.Add(archived: true))).Error);
        Assert.Equal(Goal.NotByValue, (await CreateAsync(Japan.Id, measure: "tasks")).Error);
        Assert.Equal(Goal.NotByValue, (await UpdateAsync(byTasks, new GoalInput("Viaje", KashGoalId: Japan.Id))).Error);
        Assert.Equal(Goal.NotFound, (await UpdateAsync(byTasks, new GoalInput("Viaje", KashGoalId: Japan.Id), Guid.NewGuid())).Error);

        _kash.Saves(Japan with { ImporteObjetivo = 0m });
        Assert.Equal(Goal.InvalidKashValues, (await CreateAsync(Japan.Id)).Error);
        _kash.Client.Goals = new KashReadResult.Unavailable("HTTP 500");
        Assert.Equal(KashGoalsReader.Unavailable, (await CreateAsync(Japan.Id)).Error);
        _kash.Client.Goals = new KashReadResult.TokenRejected();
        Assert.Equal(KashGoalsReader.NeedsReconnect, (await CreateAsync(Japan.Id)).Error);

        Assert.Equal(saves, _unitOfWork.SaveCalls);
        Assert.Single(_goals.Goals);
    }

    [Fact]
    public async Task An_achieved_goal_cannot_be_linked()
    {
        var id = (await CreateAsync(null, target: 2000m)).Value;
        await Handlers().Handle(new SetGoalAchievedCommand(id, true), CancellationToken.None);

        Assert.Equal(Goal.AchievedNotLinkable, (await UpdateAsync(id, new GoalInput("Viaje", KashGoalId: Japan.Id))).Error);
    }

    [Fact]
    public async Task While_linked_only_kash_changes_the_values_and_unlinking_gives_them_back()
    {
        var id = (await CreateAsync(Japan.Id)).Value;

        Assert.Equal(Goal.LinkedToKash, (await UpdateAsync(id, new GoalInput("Viaje", TargetValue: 5000m))).Error);
        Assert.Equal(Goal.LinkedToKash, (await UpdateAsync(id, new GoalInput("Viaje", StartValue: 10m))).Error);
        Assert.Equal(Goal.LinkedToKash, (await UpdateAsync(id, new GoalInput("Viaje", Unit: "$"))).Error);
        Assert.Equal(Goal.LinkedToKash, (await Handlers().Handle(new SetGoalValueCommand(id, 1m), CancellationToken.None)).Error);
        Assert.True((await UpdateAsync(id, new GoalInput("Japón 2027", StartValue: 0m, TargetValue: 3000m, Unit: "€"))).IsSuccess);
        Assert.True((await UpdateAsync(id, new GoalInput("Japón en abril"))).IsSuccess);

        Assert.Equal(Goal.NotFound, (await Handlers(Guid.NewGuid()).Handle(new UnlinkKashGoalCommand(id), CancellationToken.None)).Error);
        Assert.True((await Handlers().Handle(new UnlinkKashGoalCommand(id), CancellationToken.None)).IsSuccess);

        var goal = await OnlyAsync();
        Assert.Equal(("Japón en abril", 750m, 3000m, "€"), (goal.Title, goal.CurrentValue, goal.TargetValue, goal.Unit));
        Assert.Null(goal.KashGoalId);
        Assert.Null(goal.KashSyncedAt);
        Assert.True((await Handlers().Handle(new SetGoalValueCommand(id, 800m), CancellationToken.None)).IsSuccess);
    }

    [Fact]
    public async Task Sync_brings_the_new_amounts_with_one_read_and_never_achieves()
    {
        var car = new KashAhorro(Guid.NewGuid(), 100m, 10m, "Coche");
        _kash.Saves(Japan, car);
        await CreateAsync(Japan.Id);
        await CreateAsync(car.Id);
        var reads = _kash.Client.GoalCalls;
        _kash.Saves(Japan with { ImporteAhorrado = 1500m, Nombre = "Otro nombre" }, car with { ImporteObjetivo = 5m });

        var response = (await SyncAsync()).Value;

        Assert.Equal(("ok", 0), (response.Status, response.Missing.Count));
        Assert.Equal(reads + 1, _kash.Client.GoalCalls);
        Assert.Equal([(1500m, 3000m), (10m, 5m)], _goals.Goals.Select(g => (g.CurrentValue!.Value, g.TargetValue!.Value)));
        Assert.All(_goals.Goals, g => Assert.Null(g.AchievedAt));
        Assert.All(_goals.Goals, g => Assert.Equal("Viaje", g.Title));
    }

    [Fact]
    public async Task Sync_leaves_achieved_goals_and_invalid_amounts_alone()
    {
        var id = (await CreateAsync(Japan.Id)).Value;
        _kash.Saves(Japan with { ImporteAhorrado = 900m, ImporteObjetivo = 0m });
        await SyncAsync();
        Assert.Equal((750m, 3000m), ((await OnlyAsync()).CurrentValue, (await OnlyAsync()).TargetValue));

        await Handlers().Handle(new SetGoalAchievedCommand(id, true), CancellationToken.None);
        _kash.Saves(Japan with { ImporteAhorrado = 20m });
        await SyncAsync();
        Assert.Equal(750m, (await OnlyAsync()).CurrentValue);
    }

    [Fact]
    public async Task Only_a_good_answer_without_the_saving_counts_as_deleted()
    {
        var id = (await CreateAsync(Japan.Id)).Value;

        _kash.Client.Goals = new KashReadResult.Unavailable("tiempo agotado");
        var down = (await SyncAsync()).Value;
        Assert.Equal(("unavailable", 0), (down.Status, down.Missing.Count));

        _kash.Saves();
        Assert.Equal([id], (await SyncAsync()).Value.Missing);

        var goal = await OnlyAsync();
        Assert.Equal((750m, Japan.Id), (goal.CurrentValue, goal.KashGoalId));
    }

    [Fact]
    public async Task Disconnecting_keeps_the_link_and_a_stranger_reaches_nothing()
    {
        await CreateAsync(Japan.Id);
        var reads = _kash.Client.GoalCalls;
        Assert.Equal(Area.NotFound, (await SyncAsync(Guid.NewGuid())).Error);

        _kash.Connections.Delete((await _kash.Connections.FindAsync(User))!);
        Assert.Equal("not_connected", (await SyncAsync()).Value.Status);

        Assert.Equal(reads, _kash.Client.GoalCalls);
        Assert.Equal(Japan.Id, (await OnlyAsync()).KashGoalId);
    }
}
