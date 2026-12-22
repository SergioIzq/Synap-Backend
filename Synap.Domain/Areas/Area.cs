using SergioIzq.Domain.Kernel.Abstractions;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Synap.Domain;

/// <summary>
/// Un elemento del árbol de ámbitos del usuario (specs/ambitos). Un ámbito es simplemente un
/// elemento sin padre (ambitos-y-tareas design.md D1): solo los ámbitos guardan nombres de nivel.
///
/// <see cref="ArchivedAt"/> se guarda solo en el elemento que se archivó; que un descendiente
/// cuente como archivado se calcula subiendo por sus ancestros (design.md D2), así restaurar
/// devuelve el subárbol tal como estaba.
/// </summary>
[Table("areas")]
public sealed class Area : AbsEntity<AreaId>
{
    public const int MaxNameLength = 100;
    public const int MaxKindLength = 40;
    public const int MaxLevels = 10;
    public const int MaxLevelNameLength = 40;

    public static readonly Error NotFound = Error.NotFound("Elemento no encontrado.");
    public static readonly Error ParentNotFound = Error.NotFound("El elemento padre no existe.");
    public static readonly Error EmptyName = Error.Validation("El nombre no puede estar vacío.");
    public static readonly Error NameTooLong = Error.Validation($"El nombre no puede superar los {MaxNameLength} caracteres.");
    public static readonly Error KindTooLong = Error.Validation($"El tipo no puede superar los {MaxKindLength} caracteres.");
    public static readonly Error InvalidColor = Error.Validation("El color no es uno de los disponibles.");
    public static readonly Error InvalidIcon = Error.Validation("El icono no es uno de los disponibles.");
    public static readonly Error TooManyLevels = Error.Validation($"Un ámbito puede tener como mucho {MaxLevels} niveles.");
    public static readonly Error EmptyLevel = Error.Validation("Los nombres de nivel no pueden estar vacíos.");
    public static readonly Error LevelTooLong = Error.Validation($"Cada nombre de nivel puede tener como mucho {MaxLevelNameLength} caracteres.");
    public static readonly Error DuplicateName = Error.Validation("Ya hay un elemento con ese nombre en el mismo sitio.");
    public static readonly Error ArchivedParent = Error.Validation("No se puede crear nada dentro de un elemento archivado.");
    public static readonly Error ArchivedDestination = Error.Validation("No se puede mover a un elemento archivado.");
    public static readonly Error CyclicMove = Error.Validation("No se puede mover un elemento dentro de sí mismo ni de uno de sus descendientes.");
    public static readonly Error InvalidOrder = Error.Validation("El nuevo orden debe incluir exactamente a todos los elementos visibles de ese nivel.");
    public static readonly Error HasContent = Error.Validation("El elemento tiene contenido (elementos, tareas u objetivos). Puedes archivarlo en lugar de borrarlo.");

    private List<string>? _levelNames;

    private Area() : base(AreaId.Create(Guid.NewGuid()).Value)
    {
    }

    private Area(AreaId id, UserId userId, AreaId? parentId, string name, string? kind, string? color, string? icon, List<string>? levelNames)
        : base(id)
    {
        UserId = userId;
        ParentId = parentId;
        SetName(name);
        Kind = kind;
        Color = color;
        Icon = icon;
        _levelNames = levelNames;
    }

    public UserId UserId { get; private set; }

    /// <summary>Null en un ámbito.</summary>
    public AreaId? ParentId { get; private set; }

    public string Name { get; private set; } = null!;

    /// <summary>El nombre sin mayúsculas ni acentos; lo usa el índice de unicidad entre hermanos.</summary>
    public string NameKey { get; private set; } = null!;

    /// <summary>El tipo libre del elemento («Cliente», «Asignatura»…); nunca se deduce de los niveles.</summary>
    public string? Kind { get; private set; }

    public string? Color { get; private set; }
    public string? Icon { get; private set; }

    /// <summary>Solo con valor en un ámbito: el nivel N nombra el tipo de los elementos a N pasos.</summary>
    public IReadOnlyList<string>? LevelNames => _levelNames;

    public DateTime? ArchivedAt { get; private set; }

    /// <summary>Orden manual entre hermanos (design.md D3): 0 es el primero.</summary>
    public int Position { get; private set; }

    public bool IsRoot => ParentId is null;

    public static Result<Area> CreateRoot(
        UserId userId, string? name, IEnumerable<string>? levelNames, string? kind, string? color, string? icon)
    {
        var fields = Validate(name, kind, color, icon);
        if (fields.IsFailure)
        {
            return Result.Failure<Area>(fields.Error);
        }

        var levels = ValidateLevels(levelNames);
        if (levels.IsFailure)
        {
            return Result.Failure<Area>(levels.Error);
        }

        var (cleanName, cleanKind) = fields.Value;
        return Result.Success(new Area(AreaId.Create(Guid.NewGuid()).Value, userId, null, cleanName, cleanKind, color, icon, levels.Value));
    }

    /// <summary>Que el padre sea del usuario y no esté archivado lo comprueba quien llama.</summary>
    public static Result<Area> CreateChild(
        UserId userId, AreaId parentId, string? name, string? kind, string? color, string? icon)
    {
        var fields = Validate(name, kind, color, icon);
        if (fields.IsFailure)
        {
            return Result.Failure<Area>(fields.Error);
        }

        var (cleanName, cleanKind) = fields.Value;
        return Result.Success(new Area(AreaId.Create(Guid.NewGuid()).Value, userId, parentId, cleanName, cleanKind, color, icon, null));
    }

    /// <summary>
    /// Cambia nombre, tipo, color e icono y, en un ámbito, sus niveles. Los niveles de un elemento
    /// que no es ámbito se ignoran: solo los ámbitos los tienen (design.md D1). Cambiar los niveles
    /// no toca el tipo de los elementos ya creados (specs/ambitos).
    /// </summary>
    public Result Edit(string? name, string? kind, string? color, string? icon, IEnumerable<string>? levelNames)
    {
        var fields = Validate(name, kind, color, icon);
        if (fields.IsFailure)
        {
            return fields;
        }

        List<string>? levels = null;
        if (IsRoot)
        {
            var validated = ValidateLevels(levelNames);
            if (validated.IsFailure)
            {
                return validated;
            }

            levels = validated.Value;
        }

        var (cleanName, cleanKind) = fields.Value;
        SetName(cleanName);
        Kind = cleanKind;
        Color = color;
        Icon = icon;
        _levelNames = levels;
        return Result.Success();
    }

    /// <summary>
    /// Bajo otro elemento, o a la raíz con null. Que el destino sea del usuario, no esté archivado
    /// y no esté en el propio subárbol lo comprueba quien llama, que necesita consultar el árbol.
    /// Un ámbito que pasa a ser hijo pierde sus niveles: solo los ámbitos los tienen.
    /// </summary>
    public Result MoveTo(AreaId? parentId)
    {
        if (parentId is { } target && target == Id)
        {
            return Result.Failure(CyclicMove);
        }

        ParentId = parentId;
        if (parentId is not null)
        {
            _levelNames = null;
        }

        return Result.Success();
    }

    /// <summary>Al crear o mover bajo otro padre, quien llama lo pone detrás de sus nuevos hermanos.</summary>
    public void PlaceAt(int position) => Position = position;

    /// <summary>
    /// Reordena a todos los hijos de un mismo padre (o a los ámbitos). <paramref name="orderedIds"/>
    /// debe contener exactamente a los no archivados, que pasan a 0..n-1; los archivados conservan su
    /// orden relativo detrás, para volver a su sitio al restaurarlos (specs/ambitos).
    /// </summary>
    public static Result Reorder(IReadOnlyList<Area> siblings, IReadOnlyList<Guid> orderedIds)
    {
        var visible = siblings.Where(a => a.ArchivedAt is null).ToDictionary(a => a.Id.Value);
        if (orderedIds.Count != visible.Count || orderedIds.Distinct().Count() != orderedIds.Count || !orderedIds.All(visible.ContainsKey))
        {
            return Result.Failure(InvalidOrder);
        }

        var archived = siblings.Where(a => a.ArchivedAt is not null).OrderBy(a => a.Position).ThenBy(a => a.NameKey).ToList();
        var ordered = orderedIds.Select(id => visible[id]).Concat(archived).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Position = i;
        }

        return Result.Success();
    }

    public void Archive(DateTime nowUtc) => ArchivedAt ??= nowUtc;

    public void Restore() => ArchivedAt = null;

    private void SetName(string name)
    {
        Name = name;
        NameKey = AreaNames.Key(name);
    }

    private static Result<(string Name, string? Kind)> Validate(string? name, string? kind, string? color, string? icon)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return Result.Failure<(string, string?)>(EmptyName);
        }

        if (trimmed.Length > MaxNameLength)
        {
            return Result.Failure<(string, string?)>(NameTooLong);
        }

        var cleanKind = string.IsNullOrWhiteSpace(kind) ? null : kind.Trim();
        if (cleanKind is { Length: > MaxKindLength })
        {
            return Result.Failure<(string, string?)>(KindTooLong);
        }

        if (!AreaAppearance.IsValidColor(color))
        {
            return Result.Failure<(string, string?)>(InvalidColor);
        }

        if (!AreaAppearance.IsValidIcon(icon))
        {
            return Result.Failure<(string, string?)>(InvalidIcon);
        }

        return Result.Success<(string, string?)>((trimmed, cleanKind));
    }

    /// <summary>Null o lista vacía es «sin niveles».</summary>
    private static Result<List<string>?> ValidateLevels(IEnumerable<string>? levelNames)
    {
        var levels = levelNames?.Select(l => l?.Trim() ?? string.Empty).ToList();
        if (levels is null || levels.Count == 0)
        {
            return Result.Success<List<string>?>(null);
        }

        if (levels.Count > MaxLevels)
        {
            return Result.Failure<List<string>?>(TooManyLevels);
        }

        if (levels.Any(l => l.Length == 0))
        {
            return Result.Failure<List<string>?>(EmptyLevel);
        }

        return levels.Any(l => l.Length > MaxLevelNameLength)
            ? Result.Failure<List<string>?>(LevelTooLong)
            : Result.Success<List<string>?>(levels);
    }
}
