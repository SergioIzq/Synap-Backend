using Synap.Application.Features.Habits;
using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Habits;

internal sealed class FakeHabitRepository : IHabitWriteRepository
{
    public List<Habit> Habits { get; } = [];

    public Task<Habit?> GetOwnedByUserAsync(Guid habitId, Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(Habits.FirstOrDefault(h => h.Id.Value == habitId && h.UserId.Value == userId));

    public Task<IReadOnlyList<Habit>> ListByUserAsync(Guid userId, bool archived, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Habit>>([.. Habits.Where(h => h.UserId.Value == userId && h.IsArchived == archived)]);

    public Task<int> CountActiveAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(Habits.Count(h => h.UserId.Value == userId && !h.IsArchived));

    public Task<Habit?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Habits.FirstOrDefault(h => h.Id.Value == id));

    public void Add(Habit entity) => Habits.Add(entity);

    public Task CreateAsync(Habit entity, CancellationToken cancellationToken)
    {
        Habits.Add(entity);
        return Task.CompletedTask;
    }

    public void Update(Habit entity)
    {
    }

    public void Delete(Habit entity) => Habits.Remove(entity);
}

/// <summary>habitos 1.4 a 1.6 - specs/habitos. Sin usuario guardado, el día local es el de UTC.</summary>
public class HabitCommandTests
{
    private static readonly Guid UserGuid = Guid.NewGuid();
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private readonly FakeHabitRepository _habits = new();
    private readonly FakeUnitOfWork _unitOfWork = new();

    private HabitCommandHandlers Handlers(Guid? user = null)
        => new(_habits, new HabitClock(new FakeUserRepository()), _unitOfWork, new FakeUserContext(user ?? UserGuid));

    private Task<SergioIzq.Domain.Kernel.Abstractions.Results.Result<HabitDto>> CreateAsync(string name, int[]? days = null)
        => Handlers().Handle(new CreateHabitCommand(new HabitInput(name, null, null, days)), CancellationToken.None);

    [Fact]
    public async Task Create_saves_a_daily_habit_and_returns_it()
    {
        var result = await CreateAsync("Leer");

        Assert.True(result.IsSuccess);
        Assert.Equal("daily", result.Value.Frequency);
        Assert.True(result.Value.ScheduledToday);
        Assert.Equal(Today, result.Value.CreatedOn);
        Assert.Single(_habits.Habits);
        Assert.Equal(1, _unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task Days_outside_0_to_6_are_rejected()
    {
        var result = await CreateAsync("Leer", [7]);

        Assert.True(result.IsFailure);
        Assert.Empty(_habits.Habits);
    }

    [Fact]
    public async Task No_more_than_50_active_habits()
    {
        for (var i = 0; i < Habit.MaxActivePerUser; i++)
        {
            await CreateAsync($"Hábito {i}");
        }

        Assert.Equal(Habit.TooMany, (await CreateAsync("Uno más")).Error);

        // Archivar uno libera hueco; restaurarlo con 50 activos no se puede.
        var archived = _habits.Habits[0];
        await Handlers().Handle(new ArchiveHabitCommand(archived.Id.Value), CancellationToken.None);
        Assert.True((await CreateAsync("Uno más")).IsSuccess);
        Assert.Equal(Habit.TooMany, (await Handlers().Handle(new RestoreHabitCommand(archived.Id.Value), CancellationToken.None)).Error);
    }

    [Fact]
    public async Task Marking_returns_the_habit_with_its_stats()
    {
        var id = (await CreateAsync("Leer")).Value.Id;

        var marked = await Handlers().Handle(new SetHabitDayCommand(id, Today, true), CancellationToken.None);
        Assert.True(marked.Value.DoneToday);
        Assert.Equal(1, marked.Value.CurrentStreak);
        Assert.Equal(100, marked.Value.CompletionRate);
        Assert.Equal([Today], marked.Value.Checks);

        var unmarked = await Handlers().Handle(new SetHabitDayCommand(id, Today, false), CancellationToken.None);
        Assert.False(unmarked.Value.DoneToday);
        Assert.Null(unmarked.Value.CompletionRate);
    }

    [Fact]
    public async Task Another_users_habit_does_not_exist()
    {
        var id = (await CreateAsync("Leer")).Value.Id;
        var stranger = Guid.NewGuid();

        Assert.Equal(Habit.NotFound, (await Handlers(stranger).Handle(new SetHabitDayCommand(id, Today, true), CancellationToken.None)).Error);
        Assert.Equal(Habit.NotFound, (await Handlers(stranger).Handle(new DeleteHabitCommand(id), CancellationToken.None)).Error);
        Assert.Single(_habits.Habits);
    }

    [Fact]
    public async Task Update_archive_restore_and_delete()
    {
        var id = (await CreateAsync("Leer")).Value.Id;

        var edited = await Handlers().Handle(new UpdateHabitCommand(id, new HabitInput("Leer 20 min", "book", "blue", [1, 3])), CancellationToken.None);
        Assert.Equal("weekdays", edited.Value.Frequency);
        Assert.Equal([1, 3], edited.Value.Days);
        Assert.Equal("book", edited.Value.Icon);

        var archived = await Handlers().Handle(new ArchiveHabitCommand(id), CancellationToken.None);
        Assert.NotNull(archived.Value.ArchivedAt);

        var restored = await Handlers().Handle(new RestoreHabitCommand(id), CancellationToken.None);
        Assert.Null(restored.Value.ArchivedAt);

        Assert.True((await Handlers().Handle(new DeleteHabitCommand(id), CancellationToken.None)).IsSuccess);
        Assert.Empty(_habits.Habits);
    }

    [Fact]
    public async Task The_list_separates_active_and_archived_in_creation_order()
    {
        var first = (await CreateAsync("Leer")).Value.Id;
        await CreateAsync("Meditar");
        await Handlers().Handle(new ArchiveHabitCommand(first), CancellationToken.None);

        var handler = new GetHabitsQueryHandler(_habits, new HabitClock(new FakeUserRepository()), new FakeUserContext(UserGuid));
        var active = await handler.Handle(new GetHabitsQuery(false), CancellationToken.None);
        var archived = await handler.Handle(new GetHabitsQuery(true), CancellationToken.None);

        Assert.Equal(Today, active.Value.Date);
        Assert.Equal(["Meditar"], active.Value.Items.Select(h => h.Name));
        Assert.Equal(["Leer"], archived.Value.Items.Select(h => h.Name));
    }
}
