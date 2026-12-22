using Synap.Domain;

namespace Synap.Application.Features.Assistant.Agent;

/// <summary>
/// Encuentra un ámbito o elemento por el nombre que dijo el usuario (asistente-tareas-y-plan
/// design.md D2), sin distinguir mayúsculas ni acentos. También admite una ruta («Montrel › Web»),
/// que es como se elige entre varios que se llaman igual. Trabaja sobre el árbol del usuario, que ya
/// viene sin los archivados.
/// </summary>
internal sealed class AreaLookup
{
    private const string PathSeparator = " › ";

    /// <summary>Distingue al ámbito del elemento que se llama igual; se admite tal cual al elegir.</summary>
    private const string RootMark = " (ámbito)";

    private static readonly char[] Separators = ['›', '>', '/'];
    private static readonly string RootMarkKey = AreaNames.Key(RootMark);

    private readonly Dictionary<Guid, AreaNode> _nodes;

    public AreaLookup(IReadOnlyList<AreaNode> tree)
    {
        _nodes = tree.ToDictionary(n => n.Id);
        Roots = [.. tree.Where(n => n.ParentId is null).OrderBy(n => n.Position)];
    }

    /// <summary>Los ámbitos, en el orden del usuario.</summary>
    public IReadOnlyList<AreaNode> Roots { get; }

    /// <summary>«Montrel › ACME › Web».</summary>
    public string Path(Guid id) => string.Join(PathSeparator, Lineage(id).Select(n => n.Name));

    public AreaNode RootOf(AreaNode node) => Lineage(node.Id)[0];

    /// <summary>Todos los que encajan: uno se usa; ninguno o varios se le preguntan al usuario.</summary>
    public IReadOnlyList<AreaNode> Find(string name)
    {
        var key = AreaNames.Key(name);
        if (key.EndsWith(RootMarkKey, StringComparison.Ordinal))
        {
            var root = key[..^RootMarkKey.Length].TrimEnd();
            return [.. Roots.Where(n => AreaNames.Key(n.Name) == root)];
        }

        // El nombre entero primero: puede llevar una barra.
        var named = _nodes.Values.Where(n => AreaNames.Key(n.Name) == key).ToList();
        if (named.Count > 0)
        {
            return named;
        }

        var steps = name.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(AreaNames.Key).ToList();
        if (steps.Count < 2)
        {
            return [];
        }

        var matches = _nodes.Values.Where(n => Follows(n, steps)).ToList();

        // «Montrel › Web» es esa ruta exacta aunque también exista «Montrel › ACME › Web».
        var exact = matches.Where(n => Lineage(n.Id).Count == steps.Count).ToList();
        return exact.Count == 1 ? exact : matches;
    }

    /// <summary>Cómo nombrar cada opción para que el usuario elija y esa misma respuesta la encuentre.</summary>
    public IEnumerable<string> Choices(IReadOnlyList<AreaNode> matches)
        => matches.Select(n => n.ParentId is null ? n.Name + RootMark : Path(n.Id));

    /// <summary>Si la ruta termina en el elemento y el resto de pasos son ancestros suyos, en orden.</summary>
    private bool Follows(AreaNode node, List<string> steps)
    {
        var lineage = Lineage(node.Id).Select(n => AreaNames.Key(n.Name)).ToList();
        if (lineage[^1] != steps[^1])
        {
            return false;
        }

        var next = 0;
        foreach (var ancestor in lineage.SkipLast(1))
        {
            if (next < steps.Count - 1 && ancestor == steps[next])
            {
                next++;
            }
        }

        return next == steps.Count - 1;
    }

    private List<AreaNode> Lineage(Guid id)
    {
        var path = new List<AreaNode>();
        for (Guid? current = id; current is { } step && _nodes.TryGetValue(step, out var node); current = node.ParentId)
        {
            path.Insert(0, node);
        }

        return path;
    }
}
