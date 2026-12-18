using Dapper;
using Synap.Domain;
using Synap.Shared.Application.Interfaces;
using System.Text.Json;

namespace Synap.Infrastructure.Persistence.Data.Inbox;

/// <summary>El paso de notas de la revisión semanal (bandeja-y-revision-semanal D4).</summary>
public sealed class ReviewReadRepository : IReviewReadRepository
{
    private readonly IDbConnectionFactory _dbConnectionFactory;

    public ReviewReadRepository(IDbConnectionFactory dbConnectionFactory)
    {
        _dbConnectionFactory = dbConnectionFactory;
    }

    public async Task<(IReadOnlyList<ReviewNote> Items, int Total)> ListNotesInMotionAsync(
        Guid userId, int limit, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        const string sql = """
            SELECT n.id AS Id, n.title AS Title, left(n.content, 200) AS Excerpt, n.status AS Status,
                   n.status_changed_at AS StatusChangedAt, COUNT(*) OVER()::int AS TotalCount
            FROM notes n
            WHERE n.user_id = @UserId AND n.status IN ('InProgress', 'Paused')
            ORDER BY n.status_changed_at NULLS FIRST, n.id
            LIMIT @Limit
            """;

        var rows = (await connection.QueryAsync<Row>(new CommandDefinition(
            sql, new { UserId = userId, Limit = limit }, cancellationToken: cancellationToken))).ToList();

        var items = rows.Select(r => new ReviewNote(
            r.Id,
            r.Title,
            r.Excerpt,
            JsonNamingPolicy.CamelCase.ConvertName(r.Status),
            r.StatusChangedAt is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null)).ToList();

        return (items, rows.Count == 0 ? 0 : rows[0].TotalCount);
    }

    private sealed record Row(Guid Id, string? Title, string Excerpt, string Status, DateTime? StatusChangedAt, int TotalCount);
}
