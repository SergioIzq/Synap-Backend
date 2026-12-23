using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Synap.Domain;
using Synap.Shared.Application.Interfaces;

namespace Synap.Application.Features.Kash;

/// <summary>Hasta dónde llega el asistente con las finanzas de un usuario (finanzas-en-asistente design.md D4).</summary>
public enum KashAssistantAccess
{
    /// <summary>Este despliegue no tiene Kash.</summary>
    NotOffered,
    NotConnected,
    NotAllowed,
    Allowed,
}

/// <summary>
/// Lo que el asistente lee de Kash, y solo si el usuario lo ha permitido. El permiso se comprueba
/// en cada lectura: sin él devuelve null y no se llama a Kash.
/// </summary>
public sealed class KashFinancesReader : KashReader
{
    public KashFinancesReader(
        IKashConnectionRepository connections,
        IKashClient client,
        ISecretProtector protector,
        IOptions<KashOptions> options,
        ILogger<KashFinancesReader> logger)
        : base(connections, client, protector, options, logger)
    {
    }

    public async Task<KashAssistantAccess> AccessAsync(Guid userId, CancellationToken cancellationToken = default)
        => !IsConfigured ? KashAssistantAccess.NotOffered
            : await FindAsync(userId, cancellationToken) is not { } connection ? KashAssistantAccess.NotConnected
            : connection.InAssistant ? KashAssistantAccess.Allowed : KashAssistantAccess.NotAllowed;

    /// <param name="today">La fecha local del usuario.</param>
    public Task<KashReadResult?> ReadOverviewAsync(Guid userId, DateOnly today, CancellationToken cancellationToken = default)
        => ReadIfAllowedAsync(userId, token => Client.ReadOverviewAsync(token, today, cancellationToken), cancellationToken);

    /// <summary>Lo gastado entre dos días, los dos incluidos. Kash no admite más de un año.</summary>
    public Task<KashReadResult?> ReadSpendingAsync(Guid userId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => ReadIfAllowedAsync(userId, token => Client.ReadSpendingAsync(token, from, to, cancellationToken), cancellationToken);

    private async Task<KashReadResult?> ReadIfAllowedAsync(
        Guid userId, Func<string, Task<KashReadResult>> read, CancellationToken cancellationToken)
        => await FindAsync(userId, cancellationToken) is { InAssistant: true } connection
            ? await ReadAsync(connection, DateTime.UtcNow, read, cancellationToken)
            : null;
}
