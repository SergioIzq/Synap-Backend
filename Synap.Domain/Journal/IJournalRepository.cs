namespace Synap.Domain;

public interface IJournalRepository
{
    /// <summary>
    /// Las entradas del usuario, de la más reciente a la más antigua; sin <paramref name="from"/> o
    /// <paramref name="to"/> no hay límite por ese lado, y <paramref name="text"/> se busca sin
    /// distinguir mayúsculas ni acentos.
    /// </summary>
    Task<IReadOnlyList<JournalEntry>> ListAsync(
        Guid userId, DateOnly? from, DateOnly? to, string? text, int limit, CancellationToken cancellationToken = default);

    /// <summary>Crea la entrada de su día o sustituye la que hubiera, en una sola operación.</summary>
    Task SaveAsync(JournalEntry entry, CancellationToken cancellationToken = default);

    /// <summary>Idempotente: borrar un día sin entrada no hace nada.</summary>
    Task DeleteAsync(Guid userId, DateOnly day, CancellationToken cancellationToken = default);
}
