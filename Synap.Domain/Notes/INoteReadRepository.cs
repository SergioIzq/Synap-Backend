namespace Synap.Domain;

public interface INoteReadRepository
{
    Task<PagedResult<NoteSearchResult>> SearchAsync(
        Guid userId, NoteSearchCriteria criteria, CancellationToken cancellationToken = default);

    /// <summary>Null when the note doesn't exist or belongs to someone else - callers can't tell which.</summary>
    Task<NoteSearchResult?> GetByIdAsync(Guid userId, Guid noteId, CancellationToken cancellationToken = default);

    /// <summary>The user's tag names that are on at least one note, alphabetically.</summary>
    Task<IReadOnlyList<string>> ListTagsAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tags por nota para un conjunto de ids del usuario. Solo devuelve filas cuya nota
    /// pertenece a userId (seguridad de aislamiento). Usado para calcular el tema común en
    /// GetNoteConnectionsQueryHandler (smart-resurfacing, Decisión 1).
    /// </summary>
    Task<IReadOnlyList<(Guid NoteId, string TagName)>> GetTagsByNoteIdsAsync(
        Guid userId, IReadOnlyList<Guid> noteIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Already-validated search input: Page >= 1, PageSize within NoteSearchCriteria's bounds.
/// <paramref name="Status"/> defaults to <see cref="NoteStatusFilter.Default"/> - everything
/// except completed, unmarked notes included (note-status design.md Decision 4).
/// </summary>
public sealed record NoteSearchCriteria(
    string? SearchTerm, string? Tag, NoteType? Type, int Page, int PageSize, NoteStatusFilter? Status = null, Guid? AreaId = null)
{
    /// <summary>Never null in practice: an omitted filter is the default one.</summary>
    public NoteStatusFilter StatusFilter => Status ?? NoteStatusFilter.Default;

    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
}
