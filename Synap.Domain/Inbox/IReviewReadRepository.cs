namespace Synap.Domain;

/// <summary>Lo que la revisión semanal lee aparte de la bandeja y las tareas (specs/revision-semanal).</summary>
public interface IReviewReadRepository
{
    /// <summary>
    /// Las notas del usuario en curso o en pausa, las que llevan más tiempo en ese estado primero,
    /// como mucho <paramref name="limit"/>, con el total.
    /// </summary>
    Task<(IReadOnlyList<ReviewNote> Items, int Total)> ListNotesInMotionAsync(Guid userId, int limit, CancellationToken cancellationToken = default);
}

/// <summary>Una nota del paso de notas. <paramref name="Status"/> va con su nombre de la API («inProgress», «paused»).</summary>
public sealed record ReviewNote(Guid Id, string? Title, string Excerpt, string Status, DateTime? StatusChangedAt);
