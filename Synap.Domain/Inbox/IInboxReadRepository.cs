namespace Synap.Domain;

/// <summary>Lecturas de la bandeja de entrada (specs/bandeja «Consultar la bandeja»).</summary>
public interface IInboxReadRepository
{
    /// <summary>
    /// Las notas y tareas del usuario que siguen en la bandeja, de la más antigua a la más reciente,
    /// como mucho <paramref name="limit"/>.
    /// </summary>
    Task<IReadOnlyList<InboxEntry>> ListAsync(Guid userId, int limit, CancellationToken cancellationToken = default);

    /// <summary>Cuántas entradas tiene la bandeja del usuario.</summary>
    Task<int> CountAsync(Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Una entrada de la bandeja. <paramref name="Kind"/> es «note» o «task»; <paramref name="NoteType"/>,
/// el tipo de nota con su nombre de la API («text», «codeSnippet», «bookmark»), o null en una tarea.
/// <paramref name="Origin"/> es «telegram» o «atajo».
/// </summary>
public sealed record InboxEntry(
    string Kind,
    Guid Id,
    string? NoteType,
    string? Title,
    string? Excerpt,
    string? AreaPath,
    string Origin,
    DateTime CapturedAt);
