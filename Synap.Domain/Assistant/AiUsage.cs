using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Domain;

/// <summary>
/// Lo que el proveedor comunica de una petición de generación (optimizar-asistente design.md D4).
/// Todo es opcional: una cabecera ausente o un servicio de IA anterior lo dejan sin dato.
/// </summary>
public sealed record LlmCallInfo(LlmTokens? Usage = null, LlmDailyLimit? Limits = null, TimeSpan? RetryAfter = null);

public sealed record LlmTokens(long Input, long Cached, long Output);

/// <summary>Peticiones diarias de la cuenta del usuario; <see cref="ResetsAt"/> en UTC.</summary>
public sealed record LlmDailyLimit(int Total, int Remaining, DateTime SeenAt, DateTime ResetsAt);

/// <summary>
/// El consumo del asistente de un usuario en un día suyo y con un modelo. Nunca guarda el texto de
/// las preguntas o respuestas ni la clave.
/// </summary>
public sealed class AiUsage
{
    public UserId UserId { get; private set; }
    public DateOnly Day { get; private set; }
    public string Model { get; private set; } = null!;
    public int Requests { get; private set; }
    public long InputTokens { get; private set; }
    public long CachedTokens { get; private set; }
    public long OutputTokens { get; private set; }

    public int? LimitTotal { get; private set; }
    public int? LimitRemaining { get; private set; }
    public DateTime? LimitSeenAt { get; private set; }
    public DateTime? LimitResetsAt { get; private set; }

    private AiUsage()
    {
    }
}

/// <summary>Lo que se suma al terminar una pregunta.</summary>
public sealed record AiUsageDelta(int Requests, long InputTokens, long CachedTokens, long OutputTokens, LlmDailyLimit? Limit);

/// <summary>El consumo de un modelo; <paramref name="Limit"/> solo si sigue vigente.</summary>
public sealed record AiModelUsage(string Model, int Requests, long InputTokens, long CachedTokens, long OutputTokens, LlmDailyLimit? Limit);

public interface IAiUsageRepository
{
    /// <summary>Suma en una sola sentencia, para que dos preguntas simultáneas no se pisen.</summary>
    Task AddAsync(Guid userId, DateOnly day, string model, AiUsageDelta delta, CancellationToken cancellationToken = default);

    /// <summary>
    /// El consumo del día por modelo. Un modelo sin consumo ese día aparece, a cero, si su último
    /// límite visto sigue vigente en <paramref name="nowUtc"/>.
    /// </summary>
    Task<IReadOnlyList<AiModelUsage>> ListAsync(Guid userId, DateOnly day, DateTime nowUtc, CancellationToken cancellationToken = default);

    /// <summary>Olvida los límites vistos: son de la cuenta de Groq de la clave anterior.</summary>
    Task ClearLimitsAsync(Guid userId, CancellationToken cancellationToken = default);
}
