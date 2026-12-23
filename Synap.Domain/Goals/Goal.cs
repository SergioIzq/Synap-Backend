using SergioIzq.Domain.Kernel.Abstractions;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Synap.Domain;

/// <summary>Cómo se mide un objetivo; se elige al crearlo y no cambia.</summary>
public enum GoalMeasure
{
    Tasks,
    Value,
}

/// <summary>
/// Un objetivo de un elemento (specs/objetivos). Como las tareas, no guarda el usuario: la propiedad
/// llega por su elemento. Las tareas no saben a qué objetivos están vinculadas: el enlace vive aquí
/// (objetivos-en-ambitos design.md D1).
/// </summary>
[Table("goals")]
public sealed class Goal : AbsEntity<GoalId>
{
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 2_000;
    public const int MaxUnitLength = 20;
    public const int MaxPerArea = 50;
    public const int MaxTasks = 200;
    /// <summary>Los valores son menores que este en valor absoluto, con 2 decimales: numeric(11,2).</summary>
    public const decimal ValueLimit = 1_000_000_000m;

    public static readonly Error NotFound = Error.NotFound("Objetivo no encontrado.");
    public static readonly Error EmptyTitle = Error.Validation("El título del objetivo no puede estar vacío.");
    public static readonly Error TitleTooLong = Error.Validation($"El título del objetivo no puede superar los {MaxTitleLength} caracteres.");
    public static readonly Error DescriptionTooLong = Error.Validation($"La descripción no puede superar los {MaxDescriptionLength} caracteres.");
    public static readonly Error UnitTooLong = Error.Validation($"La unidad no puede superar los {MaxUnitLength} caracteres.");
    public static readonly Error InvalidMeasure = Error.Validation("El objetivo se mide por tareas («tasks») o por valor («value»).");
    public static readonly Error MissingValue = Error.Validation("Indica el valor.");
    public static readonly Error MissingTarget = Error.Validation("Indica el valor que quieres alcanzar.");
    public static readonly Error InvalidValue = Error.Validation("Los valores admiten 2 decimales como mucho y tienen que ser menores de 1.000.000.000.");
    public static readonly Error TargetEqualsStart = Error.Validation("La meta tiene que ser distinta del valor inicial.");
    public static readonly Error NotByValue = Error.Validation("Este objetivo se mide por tareas, no por un valor.");
    public static readonly Error NotByTasks = Error.Validation("Este objetivo se mide por un valor, no por tareas.");
    public static readonly Error TooMany = Error.Validation($"Un elemento puede tener como mucho {MaxPerArea} objetivos.");
    public static readonly Error TooManyTasks = Error.Validation($"Un objetivo puede tener como mucho {MaxTasks} tareas vinculadas.");
    public static readonly Error InvalidTasks = Error.Validation("Solo puedes vincular tareas de este elemento o de los que contiene.");

    public static readonly Error LinkedToKash = Error.Validation("Los valores de este objetivo vienen de Kash. Cámbialos allí o desvincúlalo.");
    public static readonly Error AchievedNotLinkable = Error.Validation("Este objetivo ya está conseguido. Reábrelo para vincularlo a Kash.");
    public static readonly Error InvalidKashValues = Error.Validation("Los importes de ese ahorro no sirven para un objetivo: la meta no puede ser 0 y tienen que ser menores de 1.000.000.000.");

    private const string KashUnit = "€";

    private readonly List<GoalTask> _tasks = [];

    private Goal() : base(GoalId.Create(Guid.NewGuid()).Value)
    {
    }

    private Goal(GoalId id, AreaId areaId, GoalMeasure measure) : base(id)
    {
        AreaId = areaId;
        Measure = measure;
    }

    public AreaId AreaId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string? Description { get; private set; }

    /// <summary>Un día, no un instante; si ya pasó lo decide la web con la fecha local (design.md D5).</summary>
    public DateOnly? TargetDate { get; private set; }

    public GoalMeasure Measure { get; private set; }

    /// <summary>Los tres valores son null en un objetivo por tareas y nunca en uno por valor.</summary>
    public decimal? StartValue { get; private set; }
    public decimal? CurrentValue { get; private set; }
    public decimal? TargetValue { get; private set; }
    public string? Unit { get; private set; }

    /// <summary>Cuándo lo dio el usuario por conseguido; el progreso nunca lo cambia solo.</summary>
    public DateTime? AchievedAt { get; private set; }

    /// <summary>
    /// El ahorro de Kash del que vienen los valores; null si no está vinculado. Los valores de arriba
    /// son la última copia, leída en <see cref="KashSyncedAt"/> (objetivos-con-ahorro-kash design.md D1 y D2).
    /// </summary>
    public Guid? KashGoalId { get; private set; }
    public DateTime? KashSyncedAt { get; private set; }

    public IReadOnlyList<GoalTask> Tasks => _tasks;

    /// <summary>
    /// <paramref name="measure"/> llega con su nombre de la API. Que el elemento sea del usuario y
    /// no esté archivado lo comprueba quien llama. El valor actual empieza en el inicial.
    /// </summary>
    public static Result<Goal> Create(
        AreaId areaId, string? measure, string? title, string? description, DateOnly? targetDate,
        decimal? startValue, decimal? targetValue, string? unit)
    {
        if (GoalWire.ParseMeasure(measure) is not { } parsed)
        {
            return Result.Failure<Goal>(InvalidMeasure);
        }

        var goal = new Goal(GoalId.Create(Guid.NewGuid()).Value, areaId, parsed);
        var edited = goal.Edit(title, description, targetDate, startValue, targetValue, unit);
        if (edited.IsFailure)
        {
            return Result.Failure<Goal>(edited.Error);
        }

        goal.CurrentValue = goal.StartValue;
        return Result.Success(goal);
    }

    /// <summary>
    /// Todos los campos editables a la vez. En un objetivo por valor, sin inicial es 0 y el actual no
    /// cambia; en uno por tareas, los valores y la unidad no aplican y se descartan. Vinculado a Kash,
    /// los valores y la unidad pueden faltar o venir igual, pero no cambiar.
    /// </summary>
    public Result Edit(string? title, string? description, DateOnly? targetDate, decimal? startValue, decimal? targetValue, string? unit)
    {
        var cleanTitle = title?.Trim() ?? string.Empty;
        if (cleanTitle.Length == 0) return Result.Failure(EmptyTitle);
        if (cleanTitle.Length > MaxTitleLength) return Result.Failure(TitleTooLong);

        var cleanDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (cleanDescription is { Length: > MaxDescriptionLength }) return Result.Failure(DescriptionTooLong);

        if (KashGoalId is not null)
        {
            if ((startValue ?? StartValue) != StartValue
                || (targetValue ?? TargetValue) != TargetValue
                || (string.IsNullOrWhiteSpace(unit) ? Unit : unit.Trim()) != Unit)
            {
                return Result.Failure(LinkedToKash);
            }
        }
        else if (Measure == GoalMeasure.Value)
        {
            var start = startValue ?? 0m;
            if (targetValue is not { } target) return Result.Failure(MissingTarget);
            if (!IsValidValue(start) || !IsValidValue(target)) return Result.Failure(InvalidValue);
            if (start == target) return Result.Failure(TargetEqualsStart);

            var cleanUnit = string.IsNullOrWhiteSpace(unit) ? null : unit.Trim();
            if (cleanUnit is { Length: > MaxUnitLength }) return Result.Failure(UnitTooLong);

            StartValue = start;
            TargetValue = target;
            Unit = cleanUnit;
        }

        Title = cleanTitle;
        Description = cleanDescription;
        TargetDate = targetDate;
        return Result.Success();
    }

    public Result SetValue(decimal? value)
    {
        if (Measure != GoalMeasure.Value) return Result.Failure(NotByValue);
        if (KashGoalId is not null) return Result.Failure(LinkedToKash);
        if (value is not { } current) return Result.Failure(MissingValue);
        if (!IsValidValue(current)) return Result.Failure(InvalidValue);

        CurrentValue = current;
        return Result.Success();
    }

    /// <summary>Desde aquí los valores los pone Kash: de 0 a <paramref name="target"/>, en euros.</summary>
    public Result LinkKash(Guid kashGoalId, decimal saved, decimal target, DateTime nowUtc)
    {
        if (Measure != GoalMeasure.Value) return Result.Failure(NotByValue);
        if (AchievedAt is not null) return Result.Failure(AchievedNotLinkable);
        if (!IsValidValue(saved) || !IsValidValue(target) || target == 0m) return Result.Failure(InvalidKashValues);

        KashGoalId = kashGoalId;
        StartValue = 0m;
        CurrentValue = saved;
        TargetValue = target;
        Unit = KashUnit;
        KashSyncedAt = nowUtc;
        return Result.Success();
    }

    /// <summary>Queda como uno por valor normal, con sus últimos valores. Sin vínculo, no hace nada.</summary>
    public void UnlinkKash()
    {
        KashGoalId = null;
        KashSyncedAt = null;
    }

    /// <summary>
    /// Sustituye el conjunto entero. Que las tareas nuevas sean del elemento o de sus descendientes lo
    /// comprueba quien llama (design.md D3).
    /// </summary>
    public Result SetTasks(IReadOnlyCollection<Guid> taskIds)
    {
        if (Measure != GoalMeasure.Tasks) return Result.Failure(NotByTasks);

        var wanted = taskIds.ToHashSet();
        if (wanted.Count > MaxTasks) return Result.Failure(TooManyTasks);

        // Los que siguen conservan su fila: solo se tocan los enlaces que cambian.
        _tasks.RemoveAll(t => !wanted.Contains(t.TaskId.Value));
        wanted.ExceptWith(_tasks.Select(t => t.TaskId.Value));
        _tasks.AddRange(wanted.Select(id => new GoalTask(WorkTaskId.CreateFromDatabase(id))));
        return Result.Success();
    }

    public void Achieve(DateTime nowUtc) => AchievedAt ??= nowUtc;

    public void Reopen() => AchievedAt = null;

    private static bool IsValidValue(decimal value) => Math.Abs(value) < ValueLimit && decimal.Round(value, 2) == value;
}

/// <summary>El enlace de un objetivo con una tarea; se borra con cualquiera de los dos.</summary>
public sealed class GoalTask
{
    private GoalTask()
    {
    }

    public GoalTask(WorkTaskId taskId)
    {
        TaskId = taskId;
    }

    public WorkTaskId TaskId { get; private set; }
}

/// <summary>El porcentaje entero de un objetivo, redondeado hacia abajo: 100 solo cuando está todo.</summary>
public static class GoalProgress
{
    public static int FromTasks(int done, int total) => total == 0 ? 0 : done * 100 / total;

    /// <summary>El camino recorrido del inicial a la meta, suba o baje, limitado entre 0 y 100.</summary>
    public static int FromValue(decimal start, decimal current, decimal target)
        => (int)Math.Clamp(Math.Floor((current - start) * 100m / (target - start)), 0m, 100m);
}

/// <summary>El nombre de la forma de medir en la API y en la base de datos.</summary>
public static class GoalWire
{
    public static string ToWire(GoalMeasure measure) => measure == GoalMeasure.Tasks ? "tasks" : "value";

    public static GoalMeasure? ParseMeasure(string? value) => value switch
    {
        "tasks" => GoalMeasure.Tasks,
        "value" => GoalMeasure.Value,
        _ => null,
    };
}
