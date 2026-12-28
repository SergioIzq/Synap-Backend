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

    // ---- Hora y duración (habitos-con-hora 1.2) ----

    [Fact]
    public async Task The_hour_is_added_changed_and_removed_keeping_the_checks()
    {
        var created = (await Handlers().Handle(
            new CreateHabitCommand(new HabitInput("Gimnasio", null, null, null, "18:00", 60)), CancellationToken.None)).Value;
        Assert.Equal(("18:00", 60), (created.StartTime, created.DurationMinutes));
        await Handlers().Handle(new SetHabitDayCommand(created.Id, Today, true), CancellationToken.None);

        var changed = await Handlers().Handle(
            new UpdateHabitCommand(created.Id, new HabitInput("Gimnasio", null, null, null, "07:30", 45)), CancellationToken.None);
        Assert.Equal(("07:30", 45), (changed.Value.StartTime, changed.Value.DurationMinutes));

        var removed = (await Handlers().Handle(
            new UpdateHabitCommand(created.Id, new HabitInput("Gimnasio", null, null, null)), CancellationToken.None)).Value;
        Assert.Null(removed.StartTime);
        Assert.Null(removed.DurationMinutes);
        Assert.Equal(1, removed.CurrentStreak);
        Assert.Equal([Today], removed.Checks);
    }

    [Theory]
    [InlineData("18:00", null)]
    [InlineData("25:00", 60)]
    [InlineData("seis", 60)]
    public async Task A_wrong_hour_is_rejected(string start, int? minutes)
    {
        var input = new HabitInput("Gimnasio", null, null, null, start, minutes);

        Assert.True((await Handlers().Handle(new CreateHabitCommand(input), CancellationToken.None)).IsFailure);
        Assert.Empty(_habits.Habits);
    }

    // ---- Apariciones (habitos-con-hora 1.3, specs/habitos «Consultar los hábitos por fechas») ----

    private async Task<IReadOnlyList<HabitOccurrenceDto>> OccurrencesAsync(DateOnly from, DateOnly to)
        => (await new GetHabitOccurrencesQueryHandler(_habits, new HabitClock(new FakeUserRepository()), new FakeUserContext(UserGuid))
            .Handle(new GetHabitOccurrencesQuery(from, to), CancellationToken.None)).Value;

    private Habit Stored(DateOnly createdOn, DayOfWeek[]? days = null, Guid? user = null)
    {
        var habit = Habit.Create(UserId.CreateFromDatabase(user ?? UserGuid), "Gimnasio", null, "green", days, createdOn, new TimeOnly(18, 0), 60).Value;
        _habits.Habits.Add(habit);
        return habit;
    }

    [Fact]
    public async Task A_week_returns_its_scheduled_days_and_which_are_done()
    {
        var from = Today.AddDays(-6);
        var habit = Stored(from.AddDays(-30), [from.DayOfWeek, from.AddDays(2).DayOfWeek, from.AddDays(4).DayOfWeek]);
        habit.Check(from, Today);

        var days = await OccurrencesAsync(from, Today);

        Assert.Equal([(from, true), (from.AddDays(2), false), (from.AddDays(4), false)], days.Select(d => (d.Day, d.Done)));
        Assert.All(days, d => Assert.Equal((habit.Id.Value, "18:00", 60, true), (d.HabitId, d.StartTime, d.DurationMinutes, d.CanMark)));
    }

    [Fact]
    public async Task A_done_day_no_longer_scheduled_is_still_returned_but_cannot_be_marked()
    {
        var habit = Stored(Today.AddDays(-3));
        habit.Check(Today, Today);
        habit.Edit("Gimnasio", null, null, [Today.AddDays(1).DayOfWeek]);

        var day = Assert.Single(await OccurrencesAsync(Today, Today));

        Assert.True(day.Done);
        Assert.False(day.CanMark);
    }

    [Fact]
    public async Task Nothing_before_creation_and_future_days_cannot_be_marked()
    {
        Stored(Today);

        Assert.Empty(await OccurrencesAsync(Today.AddDays(-30), Today.AddDays(-1)));
        var future = Assert.Single(await OccurrencesAsync(Today.AddDays(7), Today.AddDays(7)));
        Assert.False(future.Done);
        Assert.False(future.CanMark);
    }

    [Fact]
    public async Task Archived_and_foreign_habits_are_not_returned()
    {
        Stored(Today).Archive(DateTime.UtcNow);
        Stored(Today, user: Guid.NewGuid());

        Assert.Empty(await OccurrencesAsync(Today, Today));
    }

    [Fact]
    public async Task The_range_is_62_days_at_most()
    {
        var handler = new GetHabitOccurrencesQueryHandler(_habits, new HabitClock(new FakeUserRepository()), new FakeUserContext(UserGuid));
        async Task<bool> Valid(DateOnly? from, DateOnly? to)
            => (await handler.Handle(new GetHabitOccurrencesQuery(from, to), CancellationToken.None)).IsSuccess;

        Assert.True(await Valid(Today, Today.AddDays(61)));
        Assert.False(await Valid(Today, Today.AddDays(62)));
        Assert.False(await Valid(Today, Today.AddDays(89)));
        Assert.False(await Valid(Today, Today.AddDays(-1)));
        Assert.False(await Valid(null, Today));
    }

    /// <summary>habitos-con-hora 1.4: «Hoy» lleva la hora, si la hay.</summary>
    [Fact]
    public void Today_carries_the_hour_of_a_habit()
    {
        var timed = Synap.Application.Features.Today.TodayHabitDto.From(Stored(Today), Today);
        Assert.Equal(("18:00", 60, false), (timed.StartTime, timed.DurationMinutes, timed.DoneToday));

        var untimed = Habit.Create(UserId.CreateFromDatabase(UserGuid), "Leer", null, null, null, Today).Value;
        Assert.Null(Synap.Application.Features.Today.TodayHabitDto.From(untimed, Today).StartTime);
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
