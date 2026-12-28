using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Application.Features.Today;
using Synap.Domain;
using Synap.Shared.Application;
using System.Globalization;

namespace Synap.Application.Features.Habits;

/// <summary>
/// Un hábito tal como lo ve la web (habitos design.md D3). <see cref="Days"/> va de 0 (domingo) a 6
/// (sábado), como <c>Date.getDay()</c>; <see cref="Checks"/> son los días marcados de las últimas 8 semanas.
/// <see cref="StartTime"/> es la hora de reloj, «HH:mm» (habitos-con-hora design.md D2).
/// </summary>
public sealed record HabitDto(
    Guid Id,
    string Name,
    string? Icon,
    string? Color,
    string Frequency,
    IReadOnlyList<int> Days,
    DateOnly CreatedOn,
    DateTime? ArchivedAt,
    bool ScheduledToday,
    bool DoneToday,
    int CurrentStreak,
    int BestStreak,
    int? CompletionRate,
    IReadOnlyList<DateOnly> Checks,
    string? StartTime,
    int? DurationMinutes)
{
    public const int HistoryDays = 8 * 7;

    public static HabitDto From(Habit habit, DateOnly today)
    {
        var stats = HabitStats.Compute(habit.DaysOfWeek, habit.CreatedOn, habit.Checks.Select(c => c.Day), today);
        var from = today.AddDays(-(HistoryDays - 1));
        return new HabitDto(
            habit.Id.Value,
            habit.Name,
            habit.Icon,
            habit.Color,
            habit.DaysOfWeek == Habit.Daily ? "daily" : "weekdays",
            [.. habit.Days.Select(d => (int)d)],
            habit.CreatedOn,
            habit.ArchivedAt,
            habit.IsScheduled(today),
            habit.IsChecked(today),
            stats.CurrentStreak,
            stats.BestStreak,
            stats.CompletionRate,
            [.. habit.Checks.Select(c => c.Day).Where(d => d >= from && d <= today).Order()],
            HabitTime.Format(habit.StartTime),
            habit.DurationMinutes);
    }
}

/// <summary>GET /api/habits: el día local del usuario y sus hábitos.</summary>
public sealed record HabitsView(DateOnly Date, IReadOnlyList<HabitDto> Items);

/// <summary>
/// Los datos editables de un hábito; <see cref="Days"/> null es diario. <see cref="StartTime"/> es
/// «HH:mm» y va con <see cref="DurationMinutes"/>; sin ninguna, el hábito no tiene hora.
/// </summary>
public sealed record HabitInput(
    string? Name, string? Icon, string? Color, IReadOnlyList<int>? Days, string? StartTime = null, int? DurationMinutes = null);

/// <summary>La hora de un hábito en la API: hora de reloj, no un instante.</summary>
internal static class HabitTime
{
    private const string Pattern = "HH:mm";

    public static readonly Error Invalid = Error.Validation("La hora no es válida. Usa el formato HH:mm.");

    public static string? Format(TimeOnly? time) => time?.ToString(Pattern, CultureInfo.InvariantCulture);

    public static Result<TimeOnly?> Parse(string? time)
    {
        if (string.IsNullOrWhiteSpace(time)) return Result.Success<TimeOnly?>(null);
        return TimeOnly.TryParseExact(time, Pattern, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? Result.Success<TimeOnly?>(parsed)
            : Result.Failure<TimeOnly?>(Invalid);
    }
}

/// <summary>El día local del usuario, resuelto con su zona horaria (como «Hoy»).</summary>
public sealed class HabitClock
{
    private readonly IUserWriteRepository _users;

    public HabitClock(IUserWriteRepository users)
    {
        _users = users;
    }

    public async Task<DateOnly> TodayAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await _users.GetByIdAsync(userId, cancellationToken);
        return GetTodayQueryHandler.LocalDate(DateTime.UtcNow, user?.Timezone);
    }
}

internal static class HabitInputs
{
    public static readonly Error InvalidDay = Error.Validation("Los días de la semana van de 0 (domingo) a 6 (sábado).");

    public static Result<IReadOnlyList<DayOfWeek>?> Days(IReadOnlyList<int>? days)
    {
        if (days is null) return Result.Success<IReadOnlyList<DayOfWeek>?>(null);
        if (days.Any(d => d is < 0 or > 6)) return Result.Failure<IReadOnlyList<DayOfWeek>?>(InvalidDay);
        return Result.Success<IReadOnlyList<DayOfWeek>?>([.. days.Distinct().Select(d => (DayOfWeek)d)]);
    }
}

// ---- Consultas (specs/habitos «Consultar los hábitos») ----

public sealed record GetHabitsQuery(bool Archived) : IQuery<HabitsView>;

public sealed class GetHabitsQueryHandler : IQueryHandler<GetHabitsQuery, HabitsView>
{
    private readonly IHabitWriteRepository _habits;
    private readonly HabitClock _clock;
    private readonly IUserContext _userContext;

    public GetHabitsQueryHandler(IHabitWriteRepository habits, HabitClock clock, IUserContext userContext)
    {
        _habits = habits;
        _clock = clock;
        _userContext = userContext;
    }

    public async Task<Result<HabitsView>> Handle(GetHabitsQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var today = await _clock.TodayAsync(userId, cancellationToken);
        var habits = await _habits.ListByUserAsync(userId, request.Archived, cancellationToken);
        return Result.Success(new HabitsView(today, [.. habits.Select(h => HabitDto.From(h, today))]));
    }
}

/// <summary>
/// Un día de un hábito activo (habitos-con-hora design.md D3). <paramref name="CanMark"/> es la regla
/// del marcado, para que la web no la repita.
/// </summary>
public sealed record HabitOccurrenceDto(
    Guid HabitId, string Name, string? Icon, string? Color, DateOnly Day, string? StartTime, int? DurationMinutes, bool Done, bool CanMark);

/// <summary>GET /api/habits/occurrences: los días de los hábitos activos entre dos fechas, ambas incluidas.</summary>
public sealed record GetHabitOccurrencesQuery(DateOnly? From, DateOnly? To) : IQuery<IReadOnlyList<HabitOccurrenceDto>>
{
    public const int MaxDays = 62;
}

public sealed class GetHabitOccurrencesQueryHandler : IQueryHandler<GetHabitOccurrencesQuery, IReadOnlyList<HabitOccurrenceDto>>
{
    public static readonly Error InvalidRange = Error.Validation($"El intervalo debe tener entre 1 y {GetHabitOccurrencesQuery.MaxDays} días.");

    private readonly IHabitWriteRepository _habits;
    private readonly HabitClock _clock;
    private readonly IUserContext _userContext;

    public GetHabitOccurrencesQueryHandler(IHabitWriteRepository habits, HabitClock clock, IUserContext userContext)
    {
        _habits = habits;
        _clock = clock;
        _userContext = userContext;
    }

    public async Task<Result<IReadOnlyList<HabitOccurrenceDto>>> Handle(GetHabitOccurrencesQuery request, CancellationToken cancellationToken)
    {
        if (request.From is not { } first || request.To is not { } last
            || last < first || last.DayNumber - first.DayNumber >= GetHabitOccurrencesQuery.MaxDays)
        {
            return Result.Failure<IReadOnlyList<HabitOccurrenceDto>>(InvalidRange);
        }

        var userId = _userContext.RequireUserId();
        var today = await _clock.TodayAsync(userId, cancellationToken);
        var habits = await _habits.ListByUserAsync(userId, archived: false, cancellationToken);

        return Result.Success<IReadOnlyList<HabitOccurrenceDto>>([
            .. (from offset in Enumerable.Range(0, last.DayNumber - first.DayNumber + 1)
               let day = first.AddDays(offset)
               from habit in habits
               where habit.OccursOn(day)
               select new HabitOccurrenceDto(
                   habit.Id.Value, habit.Name, habit.Icon, habit.Color, day, HabitTime.Format(habit.StartTime), habit.DurationMinutes,
                   habit.IsChecked(day), habit.CanMark(day, today).IsSuccess))]);
    }
}

// ---- Comandos (specs/habitos «Crear y editar», «Marcar y desmarcar», «Archivar y borrar») ----

public sealed record CreateHabitCommand(HabitInput Input) : ICommand<HabitDto>;

public sealed record UpdateHabitCommand(Guid HabitId, HabitInput Input) : ICommand<HabitDto>;

public sealed record ArchiveHabitCommand(Guid HabitId) : ICommand<HabitDto>;

public sealed record RestoreHabitCommand(Guid HabitId) : ICommand<HabitDto>;

public sealed record DeleteHabitCommand(Guid HabitId) : ICommand;

/// <summary>Marca (<paramref name="Done"/> true) o desmarca un día; idempotente.</summary>
public sealed record SetHabitDayCommand(Guid HabitId, DateOnly Day, bool Done) : ICommand<HabitDto>;

public sealed class HabitCommandHandlers :
    ICommandHandler<CreateHabitCommand, HabitDto>,
    ICommandHandler<UpdateHabitCommand, HabitDto>,
    ICommandHandler<ArchiveHabitCommand, HabitDto>,
    ICommandHandler<RestoreHabitCommand, HabitDto>,
    ICommandHandler<DeleteHabitCommand>,
    ICommandHandler<SetHabitDayCommand, HabitDto>
{
    private readonly IHabitWriteRepository _habits;
    private readonly HabitClock _clock;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public HabitCommandHandlers(IHabitWriteRepository habits, HabitClock clock, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _habits = habits;
        _clock = clock;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<HabitDto>> Handle(CreateHabitCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var days = HabitInputs.Days(request.Input.Days);
        if (days.IsFailure) return Result.Failure<HabitDto>(days.Error);
        var startTime = HabitTime.Parse(request.Input.StartTime);
        if (startTime.IsFailure) return Result.Failure<HabitDto>(startTime.Error);

        if (await _habits.CountActiveAsync(userId, cancellationToken) >= Habit.MaxActivePerUser)
        {
            return Result.Failure<HabitDto>(Habit.TooMany);
        }

        var today = await _clock.TodayAsync(userId, cancellationToken);
        var created = Habit.Create(
            Synap.Shared.Domain.ValueObjects.Ids.UserId.CreateFromDatabase(userId),
            request.Input.Name, request.Input.Icon, request.Input.Color, days.Value, today,
            startTime.Value, request.Input.DurationMinutes);
        if (created.IsFailure) return Result.Failure<HabitDto>(created.Error);

        await _habits.CreateAsync(created.Value, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(HabitDto.From(created.Value, today));
    }

    public Task<Result<HabitDto>> Handle(UpdateHabitCommand request, CancellationToken cancellationToken)
        => ChangeAsync(request.HabitId, (habit, _) =>
        {
            var days = HabitInputs.Days(request.Input.Days);
            if (days.IsFailure) return Task.FromResult(Result.Failure(days.Error));
            var startTime = HabitTime.Parse(request.Input.StartTime);
            if (startTime.IsFailure) return Task.FromResult(Result.Failure(startTime.Error));
            return Task.FromResult(habit.Edit(
                request.Input.Name, request.Input.Icon, request.Input.Color, days.Value, startTime.Value, request.Input.DurationMinutes));
        }, cancellationToken);

    public Task<Result<HabitDto>> Handle(ArchiveHabitCommand request, CancellationToken cancellationToken)
        => ChangeAsync(request.HabitId, (habit, _) =>
        {
            habit.Archive(DateTime.UtcNow);
            return Task.FromResult(Result.Success());
        }, cancellationToken);

    public Task<Result<HabitDto>> Handle(RestoreHabitCommand request, CancellationToken cancellationToken)
        => ChangeAsync(request.HabitId, async (habit, userId) =>
        {
            if (!habit.IsArchived) return Result.Success();
            if (await _habits.CountActiveAsync(userId, cancellationToken) >= Habit.MaxActivePerUser)
            {
                return Result.Failure(Habit.TooMany);
            }

            habit.Restore();
            return Result.Success();
        }, cancellationToken);

    public async Task<Result> Handle(DeleteHabitCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var habit = await _habits.GetOwnedByUserAsync(request.HabitId, userId, cancellationToken);
        if (habit is null) return Result.Failure(Habit.NotFound);

        _habits.Delete(habit);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<HabitDto>> Handle(SetHabitDayCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var today = await _clock.TodayAsync(userId, cancellationToken);
        return await ChangeAsync(request.HabitId, (habit, _) => Task.FromResult(
            request.Done ? habit.Check(request.Day, today) : habit.Uncheck(request.Day, today)), cancellationToken, today);
    }

    /// <summary>Carga el hábito del usuario (ajeno = inexistente), aplica el cambio y lo devuelve con sus estadísticas.</summary>
    private async Task<Result<HabitDto>> ChangeAsync(
        Guid habitId, Func<Habit, Guid, Task<Result>> change, CancellationToken cancellationToken, DateOnly? today = null)
    {
        var userId = _userContext.RequireUserId();
        var habit = await _habits.GetOwnedByUserAsync(habitId, userId, cancellationToken);
        if (habit is null) return Result.Failure<HabitDto>(Habit.NotFound);

        var changed = await change(habit, userId);
        if (changed.IsFailure) return Result.Failure<HabitDto>(changed.Error);

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(HabitDto.From(habit, today ?? await _clock.TodayAsync(userId, cancellationToken)));
    }
}
