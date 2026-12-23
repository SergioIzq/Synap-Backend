using SergioIzq.Domain.Kernel.Abstractions;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Synap.Domain;

/// <summary>
/// La conexión de un usuario con Kash, su aplicación de finanzas (conexion-y-avisos-kash design.md
/// D3). Su clave es el id del usuario: una como mucho por usuario. Solo guarda el token, cifrado;
/// nunca datos financieros.
/// </summary>
[Table("kash_connections")]
public sealed class KashConnection : AbsEntity<UserId>
{
    private KashConnection() : base(UserId.Create(Guid.NewGuid()).Value)
    {
    }

    private KashConnection(UserId userId) : base(userId)
    {
    }

    public string TokenEncrypted { get; private set; } = null!;
    public string TokenLast4 { get; private set; } = null!;
    public DateTime ConnectedAt { get; private set; }

    /// <summary>Desde cuándo Kash rechaza el token; null si funciona.</summary>
    public DateTime? NeedsReconnectSince { get; private set; }

    /// <summary>Si el briefing lleva los importes a Telegram; desactivado por defecto (D7).</summary>
    public bool InBriefing { get; private set; }

    /// <summary>Si el asistente puede leer las finanzas, que pasan por Groq; desactivado por defecto.</summary>
    public bool InAssistant { get; private set; }

    public static KashConnection Create(Guid userId, string tokenEncrypted, string tokenLast4, DateTime nowUtc)
    {
        var connection = new KashConnection(UserId.CreateFromDatabase(userId));
        connection.ReplaceToken(tokenEncrypted, tokenLast4, nowUtc);
        return connection;
    }

    /// <summary>Conectar de nuevo sustituye el token y conserva los ajustes.</summary>
    public void ReplaceToken(string tokenEncrypted, string tokenLast4, DateTime nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenEncrypted);
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenLast4);

        TokenEncrypted = tokenEncrypted;
        TokenLast4 = tokenLast4;
        ConnectedAt = nowUtc;
        NeedsReconnectSince = null;
    }

    public void IncludeInBriefing(bool include) => InBriefing = include;

    public void AllowInAssistant(bool allow) => InAssistant = allow;
}

public interface IKashConnectionRepository : IWriteRepository<KashConnection, UserId>
{
    /// <summary>La conexión del usuario, solo para leerla; null si no tiene.</summary>
    Task<KashConnection?> FindAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marca (o quita, con null) que hay que reconectar, y lo guarda. Solo si el token sigue siendo
    /// <paramref name="tokenEncrypted"/>: una lectura que empezó con el token anterior no puede
    /// marcar la conexión recién renovada.
    /// </summary>
    Task SetNeedsReconnectAsync(
        Guid userId, string tokenEncrypted, DateTime? sinceUtc, CancellationToken cancellationToken = default);
}
