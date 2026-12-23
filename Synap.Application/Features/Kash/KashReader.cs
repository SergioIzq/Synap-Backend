using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Synap.Domain;
using Synap.Shared.Application.Interfaces;

namespace Synap.Application.Features.Kash;

/// <summary>
/// Leer Kash con la conexión de un usuario: descifra el token, marca la conexión cuando Kash lo
/// rechaza y quita la marca cuando vuelve a funcionar. Los registros nunca llevan token ni datos.
/// </summary>
public abstract class KashReader
{
    private readonly IKashConnectionRepository _connections;
    private readonly ISecretProtector _protector;
    private readonly KashOptions _options;
    private readonly ILogger _logger;

    protected KashReader(
        IKashConnectionRepository connections, IKashClient client, ISecretProtector protector, IOptions<KashOptions> options, ILogger logger)
    {
        _connections = connections;
        Client = client;
        _protector = protector;
        _options = options.Value;
        _logger = logger;
    }

    protected IKashClient Client { get; }

    protected bool IsConfigured => _options.IsConfigured;

    /// <summary>La conexión del usuario; null si no tiene o si el despliegue no tiene Kash.</summary>
    protected async Task<KashConnection?> FindAsync(Guid userId, CancellationToken cancellationToken)
        => IsConfigured ? await _connections.FindAsync(userId, cancellationToken) : null;

    protected async Task<KashReadResult> ReadAsync(
        KashConnection connection, DateTime nowUtc, Func<string, Task<KashReadResult>> read, CancellationToken cancellationToken)
    {
        // Ilegible si se cambió la clave maestra: solo se arregla volviendo a conectar.
        var result = _protector.TryUnprotect(connection.TokenEncrypted, out var token)
            ? await read(token)
            : new KashReadResult.TokenRejected();

        var userId = connection.Id.Value;
        switch (result)
        {
            case KashReadResult.TokenRejected when connection.NeedsReconnectSince is null:
                _logger.LogWarning("Kash rechaza el token de {UserId}: hay que reconectar", userId);
                await _connections.SetNeedsReconnectAsync(userId, connection.TokenEncrypted, nowUtc, cancellationToken);
                break;

            case KashReadResult.TokenRejected:
                break;

            case KashReadResult.Unavailable(var cause):
                _logger.LogWarning("No se pudo leer Kash para {UserId}: {Cause}", userId, cause);
                break;

            default:
                if (connection.NeedsReconnectSince is not null)
                {
                    await _connections.SetNeedsReconnectAsync(userId, connection.TokenEncrypted, null, cancellationToken);
                }

                break;
        }

        return result;
    }
}
