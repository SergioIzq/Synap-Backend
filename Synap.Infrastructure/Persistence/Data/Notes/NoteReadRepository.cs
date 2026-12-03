using Dapper;
using Synap.Domain;
using Synap.Shared.Application.Interfaces;

namespace Synap.Infrastructure.Persistence.Data.Notes;

/// <summary>
/// Dapper + Postgres full-text search (specs/knowledge-vault "Full-text search") - the one
/// genuine reporting-style read, unlike Identity's EF-based reads (see design.md Decision 7
/// amendment and UserReadRepository's own comment on the distinction). Matches against the
/// indexed notes.search_vector column (Spanish, accent-insensitive - migration
/// AddNoteSearchVector) and pages with LIMIT/OFFSET; COUNT(*) OVER() returns the total in the
/// same round trip.
/// </summary>
public sealed class NoteReadRepository : INoteReadRepository
{
    private readonly IDbConnectionFactory _dbConnectionFactory;

    public NoteReadRepository(IDbConnectionFactory dbConnectionFactory)
    {
        _dbConnectionFactory = dbConnectionFactory;
    }

    public async Task<PagedResult<NoteSearchResult>> SearchAsync(
        Guid userId, NoteSearchCriteria criteria, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        // websearch_to_tsquery accepts free text safely (quotes, -exclusion, OR) and never
        // throws on user input, unlike to_tsquery.
        const string notesSql = """
            WITH q AS (
                SELECT CASE WHEN @SearchTerm IS NULL THEN NULL
                            ELSE websearch_to_tsquery('public.spanish_unaccent', @SearchTerm) END AS query
            )
            SELECT n.id AS Id, n.title AS Title, n.content AS Content, n.note_type AS Type,
                   n.created_at AS CreatedAt, n.updated_at AS UpdatedAt,
                   n.status AS Status, n.status_changed_at AS StatusChangedAt,
                   n.metadata_title AS MetadataTitle, n.metadata_description AS MetadataDescription,
                   n.metadata_image_url AS MetadataImageUrl, n.last_viewed_at AS LastViewedAt,
                   n.area_id AS AreaId, (SELECT a.name FROM areas a WHERE a.id = n.area_id) AS AreaName,
                   COUNT(*) OVER() AS TotalCount
            FROM notes n, q
            WHERE n.user_id = @UserId
              AND (q.query IS NULL OR n.search_vector @@ q.query)
              AND (@Type IS NULL OR n.note_type = @Type)
              AND (@AreaId::uuid IS NULL OR n.area_id = @AreaId)
              AND (@AnyStatus
                   OR (@IncludeWithoutStatus AND n.status IS NULL)
                   OR n.status = ANY(@Statuses))
              AND (@Tag IS NULL OR EXISTS (
                    SELECT 1 FROM note_tags nt
                    JOIN tags t ON t.id = nt.tag_id
                    WHERE nt.note_id = n.id AND t.name = @Tag))
            ORDER BY
              CASE WHEN q.query IS NOT NULL THEN ts_rank(n.search_vector, q.query) END DESC NULLS LAST,
              n.created_at DESC,
              n.id
            LIMIT @PageSize OFFSET @Offset
            """;

        var rows = (await connection.QueryAsync<NoteRow>(new CommandDefinition(
            notesSql,
            new
            {
                UserId = userId,
                criteria.SearchTerm,
                criteria.Tag,
                criteria.AreaId,
                Type = criteria.Type?.ToString(),
                criteria.PageSize,
                Offset = (criteria.Page - 1) * criteria.PageSize,
                AnyStatus = criteria.StatusFilter.MatchesEverything,
                criteria.StatusFilter.IncludeWithoutStatus,
                Statuses = StatusNames(criteria),
            },
            cancellationToken: cancellationToken))).ToList();

        if (rows.Count == 0)
        {
            // Past the last page COUNT(*) OVER() has no row to ride on - fetch the total apart so
            // the client still learns how many matches exist.
            var total = criteria.Page == 1 ? 0 : await CountAsync(connection, userId, criteria, cancellationToken);
            return new PagedResult<NoteSearchResult>([], criteria.Page, criteria.PageSize, total);
        }

        var items = await WithTagsAsync(connection, rows, cancellationToken);

        return new PagedResult<NoteSearchResult>(items, criteria.Page, criteria.PageSize, (int)rows[0].TotalCount);
    }

    public async Task<NoteSearchResult?> GetByIdAsync(Guid userId, Guid noteId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        const string noteSql = """
            SELECT n.id AS Id, n.title AS Title, n.content AS Content, n.note_type AS Type,
                   n.created_at AS CreatedAt, n.updated_at AS UpdatedAt,
                   n.status AS Status, n.status_changed_at AS StatusChangedAt,
                   n.metadata_title AS MetadataTitle, n.metadata_description AS MetadataDescription,
                   n.metadata_image_url AS MetadataImageUrl, n.last_viewed_at AS LastViewedAt,
                   n.area_id AS AreaId, (SELECT a.name FROM areas a WHERE a.id = n.area_id) AS AreaName,
                   1::bigint AS TotalCount
            FROM notes n
            WHERE n.id = @NoteId AND n.user_id = @UserId
            """;

        var row = await connection.QuerySingleOrDefaultAsync<NoteRow>(new CommandDefinition(
            noteSql, new { NoteId = noteId, UserId = userId }, cancellationToken: cancellationToken));

        return row is null ? null : (await WithTagsAsync(connection, [row], cancellationToken))[0];
    }

    public async Task<IReadOnlyList<string>> ListTagsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        // Only tags still on a note: deleting a note leaves its tag rows behind, and offering
        // those in the filter would always lead to an empty result.
        const string tagsSql = """
            SELECT t.name
            FROM tags t
            WHERE t.user_id = @UserId
              AND EXISTS (SELECT 1 FROM note_tags nt WHERE nt.tag_id = t.id)
            ORDER BY t.name
            """;

        return (await connection.QueryAsync<string>(new CommandDefinition(
            tagsSql, new { UserId = userId }, cancellationToken: cancellationToken))).ToList();
    }

    public async Task<IReadOnlyList<(Guid NoteId, string TagName)>> GetTagsByNoteIdsAsync(
        Guid userId, IReadOnlyList<Guid> noteIds, CancellationToken cancellationToken = default)
    {
        if (noteIds.Count == 0)
        {
            return [];
        }

        using var connection = _dbConnectionFactory.CreateConnection();

        const string sql = """
            SELECT nt.note_id AS NoteId, t.name AS Name
            FROM note_tags nt
            JOIN tags t ON t.id = nt.tag_id
            JOIN notes n ON n.id = nt.note_id
            WHERE nt.note_id = ANY(@NoteIds) AND n.user_id = @UserId
            """;

        var rows = await connection.QueryAsync<NoteTagRow>(new CommandDefinition(
            sql,
            new { NoteIds = noteIds.ToArray(), UserId = userId },
            cancellationToken: cancellationToken));

        return rows.Select(r => (r.NoteId, r.Name)).ToList();
    }

    private static async Task<List<NoteSearchResult>> WithTagsAsync(
        System.Data.IDbConnection connection, IReadOnlyList<NoteRow> rows, CancellationToken cancellationToken)
    {
        const string tagsSql = """
            SELECT nt.note_id AS NoteId, t.name AS Name
            FROM note_tags nt
            JOIN tags t ON t.id = nt.tag_id
            WHERE nt.note_id = ANY(@NoteIds)
            """;

        var tagRows = await connection.QueryAsync<NoteTagRow>(new CommandDefinition(
            tagsSql,
            new { NoteIds = rows.Select(r => r.Id).ToArray() },
            cancellationToken: cancellationToken));

        var tagsByNoteId = tagRows
            .GroupBy(t => t.NoteId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(t => t.Name).ToList());

        return rows
            .Select(r => new NoteSearchResult(
                r.Id,
                r.Title,
                r.Content,
                Enum.Parse<NoteType>(r.Type),
                r.CreatedAt,
                r.UpdatedAt,
                r.Status is null ? null : Enum.Parse<NoteStatus>(r.Status),
                tagsByNoteId.GetValueOrDefault(r.Id, []),
                r.MetadataTitle,
                r.MetadataDescription,
                r.MetadataImageUrl,
                r.LastViewedAt,
                r.AreaId,
                r.AreaName))
            .ToList();
    }

    private static Task<int> CountAsync(
        System.Data.IDbConnection connection, Guid userId, NoteSearchCriteria criteria, CancellationToken cancellationToken)
    {
        const string countSql = """
            SELECT COUNT(*)::int
            FROM notes n
            WHERE n.user_id = @UserId
              AND (@SearchTerm IS NULL OR n.search_vector @@ websearch_to_tsquery('public.spanish_unaccent', @SearchTerm))
              AND (@Type IS NULL OR n.note_type = @Type)
              AND (@AreaId::uuid IS NULL OR n.area_id = @AreaId)
              AND (@AnyStatus
                   OR (@IncludeWithoutStatus AND n.status IS NULL)
                   OR n.status = ANY(@Statuses))
              AND (@Tag IS NULL OR EXISTS (
                    SELECT 1 FROM note_tags nt
                    JOIN tags t ON t.id = nt.tag_id
                    WHERE nt.note_id = n.id AND t.name = @Tag))
            """;

        return connection.ExecuteScalarAsync<int>(new CommandDefinition(
            countSql,
            new
            {
                UserId = userId,
                criteria.SearchTerm,
                criteria.Tag,
                criteria.AreaId,
                Type = criteria.Type?.ToString(),
                AnyStatus = criteria.StatusFilter.MatchesEverything,
                criteria.StatusFilter.IncludeWithoutStatus,
                Statuses = StatusNames(criteria),
            },
            cancellationToken: cancellationToken));
    }

    /// <summary>
    /// The statuses as stored (by name). Always an array, never null, even when no status was
    /// named: `= ANY(ARRAY[]::text[])` is simply false, which is exactly the intent, whereas a
    /// typed null makes Postgres give up with "could not determine data type of parameter".
    ///
    /// Note what the SQL around this does NOT say: `n.status &lt;&gt; 'Completed'`. In Postgres
    /// `NULL &lt;&gt; 'Completed'` is NULL, which WHERE discards, so that version would silently
    /// hide every note carrying no status - most of a vault (note-status design.md Decision 2,
    /// and specs/knowledge-vault "A note without a status is never hidden by default"). The
    /// default filter instead names the statuses it wants and asks for IS NULL explicitly.
    /// </summary>
    private static string[] StatusNames(NoteSearchCriteria criteria)
        => criteria.StatusFilter.Statuses.Select(s => s.ToString()).ToArray();

    private sealed record NoteRow(
        Guid Id, string? Title, string Content, string Type, DateTime CreatedAt, DateTime UpdatedAt,
        string? Status, DateTime? StatusChangedAt,
        string? MetadataTitle, string? MetadataDescription, string? MetadataImageUrl,
        DateTime? LastViewedAt, Guid? AreaId, string? AreaName, long TotalCount);

    private sealed record NoteTagRow(Guid NoteId, string Name);
}
