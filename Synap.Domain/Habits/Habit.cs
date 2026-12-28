using SergioIzq.Domain.Kernel.Abstractions;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Synap.Domain;

/// <summary>
/// Un hábito del usuario (specs/habitos). La frecuencia es una máscara de días de la semana
/// (bit <c>1 &lt;&lt; (int)DayOfWeek</c>; <see cref="Daily"/> = todos), y los días cumplidos son
/// sus <see cref="Checks"/>: los fallos se deducen de la frecuencia y la ausencia de marca, sin
/// guardar una fila por día programado (habitos design.md D1).
/// </summary>
[Table("habits")]
public sealed class Habit : AbsEntity<HabitId>
{
    public const int MaxNameLength = 100;
    public const int MaxActivePerUser = 50;
    /// <summary>Hoy y los 7 días anteriores (specs/habitos «Marcar y desmarcar un día»).</summary>
    public const int CheckWindowDays = 7;
    public const int Daily = 0b111_1111;
    /// <summary>Los mismos límites que un bloque de tiempo.</summary>
    public const int MinDurationMinutes = 15;
    public const int MaxDurationMinutes = 12 * 60;

    public static readonly Error NotFound = Error.NotFound("Hábito no encontrado.");
    public static readonly Error EmptyName = Error.Validation("El nombre no puede estar vacío.");
    public static readonly Error NameTooLong = Error.Validation($"El nombre no puede superar los {MaxNameLength} caracteres.");
    public static readonly Error NoDays = Error.Validation("Elige al menos un día de la semana.");
    public static readonly Error InvalidColor = Error.Validation("El color no es uno de los disponibles.");
    public static readonly Error InvalidIcon = Error.Validation("El icono no es uno de los disponibles.");
    public static readonly Error TooMany = Error.Validation($"Puedes tener como mucho {MaxActivePerUser} hábitos activos.");
    public static readonly Error IncompleteTime = Error.Validation("Indica la hora y la duración, o ninguna de las dos.");
    public static readonly Error BadDuration = Error.Validation("Un hábito tiene que durar entre 15 minutos y 12 horas.");
    public static readonly Error PastMidnight = Error.Validation("El hábito tiene que terminar el mismo día, como muy tarde a medianoche.");
    public static readonly Error DayOutOfWindow = Error.Validation($"Solo puedes marcar hoy o uno de los {CheckWindowDays} días anteriores.");
    public static readonly Error DayNotScheduled = Error.Validation("Ese día no está programado para este hábito.");
    public static readonly Error BeforeCreation = Error.Validation("Ese día es anterior a la creación del hábito.");
    public static readonly Error Archived = Error.Validation("Un hábito archivado no admite marcas.");

    private readonly List<HabitCheck> _checks = [];

    private Habit() : base(HabitId.Create(Guid.NewGuid()).Value)
    {
    }

    private Habit(HabitId id, UserId userId, DateOnly createdOn) : base(id)
    {
        UserId = userId;
        CreatedOn = createdOn;
    }

    public UserId UserId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? Icon { get; private set; }
    public string? Color { get; private set; }
    public int DaysOfWeek { get; private set; } = Daily;
    /// <summary>
    /// La hora de reloj en que empieza y lo que dura, iguales todos sus días: las dos o ninguna
    /// (habitos-con-hora design.md D1).
    /// </summary>
    public TimeOnly? StartTime { get; private set; }
    public int? DurationMinutes { get; private set; }
    /// <summary>El día local del usuario en que se creó.</summary>
    public DateOnly CreatedOn { get; private set; }
    public DateTime? ArchivedAt { get; private set; }
    public IReadOnlyList<HabitCheck> Checks => _checks;

    public bool IsArchived => ArchivedAt is not null;

    /// <param name="days">Null o vacío no es lo mismo: null es diario; una lista vacía, un error.</param>
    public static Result<Habit> Create(
        UserId userId, string? name, string? icon, string? color, IEnumerable<DayOfWeek>? days, DateOnly today,
        TimeOnly? startTime = null, int? durationMinutes = null)
    {
        var habit = new Habit(HabitId.Create(Guid.NewGuid()).Value, userId, today);
        var edited = habit.Edit(name, icon, color, days, startTime, durationMinutes);
        return edited.IsFailure ? Result.Failure<Habit>(edited.Error) : Result.Success(habit);
    }

    /// <summary>
    /// Cambiar la frecuencia o la hora conserva los días ya marcados (specs/habitos «Crear y editar un
    /// hábito»). Sin hora ni duración, el hábito se queda sin ellas.
    /// </summary>
    public Result Edit(
        string? name, string? icon, string? color, IEnumerable<DayOfWeek>? days, TimeOnly? startTime = null, int? durationMinutes = null)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return Result.Failure(EmptyName);
        if (trimmed.Length > MaxNameLength) return Result.Failure(NameTooLong);

        var cleanIcon = string.IsNullOrWhiteSpace(icon) ? null : icon;
        var cleanColor = string.IsNullOrWhiteSpace(color) ? null : color;
        if (!AreaAppearance.IsValidIcon(cleanIcon)) return Result.Failure(InvalidIcon);
        if (!AreaAppearance.IsValidColor(cleanColor)) return Result.Failure(InvalidColor);

        var mask = days is null ? Daily : days.Aggregate(0, (m, d) => m | (1 << (int)d));
        if (mask == 0) return Result.Failure(NoDays);

        if (startTime is null != durationMinutes is null) return Result.Failure(IncompleteTime);
        if (durationMinutes is < MinDurationMinutes or > MaxDurationMinutes) return Result.Failure(BadDuration);
        if (startTime is { } start && start.ToTimeSpan() + TimeSpan.FromMinutes(durationMinutes!.Value) > TimeSpan.FromDays(1))
        {
            return Result.Failure(PastMidnight);
        }

        Name = trimmed;
        Icon = cleanIcon;
        Color = cleanColor;
        DaysOfWeek = mask;
        StartTime = startTime;
        DurationMinutes = durationMinutes;
        return Result.Success();
    }

    public bool IsScheduled(DateOnly day) => IsScheduled(DaysOfWeek, day);

    public static bool IsScheduled(int daysOfWeek, DateOnly day) => (daysOfWeek & (1 << (int)day.DayOfWeek)) != 0;

    public IReadOnlyList<DayOfWeek> Days => [.. Enum.GetValues<DayOfWeek>().Where(d => (DaysOfWeek & (1 << (int)d)) != 0)];

    public bool IsChecked(DateOnly day) => _checks.Any(c => c.Day == day);

    /// <summary>Los días del hábito que se ven: los programados desde su creación y los cumplidos.</summary>
    public bool OccursOn(DateOnly day) => IsChecked(day) || (day >= CreatedOn && IsScheduled(day));

    /// <summary>Si ese día ocupa su rato: cumplido deja de ocuparlo (habitos-con-hora design.md D4).</summary>
    public bool TakesTimeOn(DateOnly day) => !IsArchived && StartTime is not null && IsScheduled(day) && !IsChecked(day);

    /// <summary>Idempotente: marcar un día ya marcado no cambia nada.</summary>
    public Result Check(DateOnly day, DateOnly today)
    {
        var allowed = CanMark(day, today);
        if (allowed.IsFailure) return allowed;
        if (!IsChecked(day)) _checks.Add(new HabitCheck(day));
        return Result.Success();
    }

    /// <summary>Idempotente: desmarcar un día sin marcar no cambia nada.</summary>
    public Result Uncheck(DateOnly day, DateOnly today)
    {
        var allowed = CanMark(day, today);
        if (allowed.IsFailure) return allowed;
        _checks.RemoveAll(c => c.Day == day);
        return Result.Success();
    }

    public void Archive(DateTime nowUtc) => ArchivedAt ??= nowUtc;

    public void Restore() => ArchivedAt = null;

    public Result CanMark(DateOnly day, DateOnly today)
    {
        if (IsArchived) return Result.Failure(Archived);
        if (day > today || day < today.AddDays(-CheckWindowDays)) return Result.Failure(DayOutOfWindow);
        if (day < CreatedOn) return Result.Failure(BeforeCreation);
        if (!IsScheduled(day)) return Result.Failure(DayNotScheduled);
        return Result.Success();
    }
}

/// <summary>Un día en que el hábito se cumplió, en el calendario local del usuario.</summary>
public sealed class HabitCheck
{
    private HabitCheck()
    {
    }

    public HabitCheck(DateOnly day)
    {
        Day = day;
    }

    public DateOnly Day { get; private set; }
}
