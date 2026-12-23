using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Synap.Domain;
using Synap.Shared.Application.Interfaces;

namespace Synap.Application.Features.Kash;

/// <summary>
/// Los avisos de Kash de un usuario para su día local, leídos al momento y sin guardarlos
/// (conexion-y-avisos-kash design.md D1 y D6). Es el único sitio que filtra lo que Kash deja al
/// cliente, y el que marca la conexión cuando Kash rechaza el token.
/// </summary>
public sealed class KashNoticesReader
{
    private readonly IKashConnectionRepository _connections;
    private readonly IKashClient _client;
    private readonly ISecretProtector _protector;
    private readonly KashOptions _options;
    private readonly ILogger<KashNoticesReader> _logger;

    public KashNoticesReader(
        IKashConnectionRepository connections,
        IKashClient client,
        ISecretProtector protector,
        IOptions<KashOptions> options,
        ILogger<KashNoticesReader> logger)
    {
        _connections = connections;
        _client = client;
        _protector = protector;
        _options = options.Value;
        _logger = logger;
    }

    /// <param name="forBriefing">
    /// Con true, una conexión sin el ajuste del briefing cuenta como sin conectar y no se lee Kash.
    /// </param>
    public async Task<KashMoney> ReadAsync(
        Guid userId, DateTime nowUtc, string? timezone, bool forBriefing = false, CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured
            || await _connections.FindAsync(userId, cancellationToken) is not { } connection
            || (forBriefing && !connection.InBriefing))
        {
            return new KashMoney.NotConnected();
        }

        // Ilegible si se cambió la clave maestra: solo se arregla volviendo a conectar.
        var localNow = UserClock.ToLocal(nowUtc, timezone);
        var read = _protector.TryUnprotect(connection.TokenEncrypted, out var token)
            ? await _client.ReadNoticesAsync(token, DateOnly.FromDateTime(localNow), cancellationToken)
            : new KashReadResult.TokenRejected();

        switch (read)
        {
            case KashReadResult.Ok(var data):
                if (connection.NeedsReconnectSince is not null)
                {
                    await _connections.SetNeedsReconnectAsync(userId, connection.TokenEncrypted, null, cancellationToken);
                }

                return new KashMoney.Ok(Filter(data, localNow, timezone));

            case KashReadResult.TokenRejected:
                if (connection.NeedsReconnectSince is null)
                {
                    _logger.LogWarning("Kash rechaza el token de {UserId}: hay que reconectar", userId);
                    await _connections.SetNeedsReconnectAsync(userId, connection.TokenEncrypted, nowUtc, cancellationToken);
                }

                return new KashMoney.NeedsReconnect();

            default:
                _logger.LogWarning(
                    "No se pudo leer Kash para {UserId}: {Cause}", userId, ((KashReadResult.Unavailable)read).Cause);
                return new KashMoney.Unavailable();
        }
    }

    private static KashNotices Filter(KashNotificaciones data, DateTime localNow, string? timezone)
    {
        var today = DateOnly.FromDateTime(localNow);
        var spent = data.GastadoMes.GroupBy(g => g.CategoriaId).ToDictionary(g => g.Key, g => g.Sum(x => x.Gastado));

        return new KashNotices(
            data.Saldos
                .OrderBy(s => s.PrimerNegativo)
                .Select(s => new KashAccountAtRisk(
                    s.Nombre ?? "Cuenta sin nombre", DateOnly.FromDateTime(s.PrimerNegativo), s.Minimo))
                .ToList(),
            data.Cargos
                .Select(c => (Charge: c, At: LocalTime(c.Fecha, timezone)))
                // Kash manda los de hoy desde las 00:00; los que ya han pasado no se avisan.
                .Where(c => c.At > localNow && DateOnly.FromDateTime(c.At) <= today.AddDays(1))
                .OrderBy(c => c.At)
                .Select(c => new KashCharge(
                    c.Charge.Concepto ?? "Sin concepto", c.Charge.Importe, DateOnly.FromDateTime(c.At) == today))
                .ToList(),
            data.Presupuestos
                .Select(p => new KashExceededBudget(
                    p.CategoriaNombre ?? "Sin categoría", spent.GetValueOrDefault(p.CategoriaId), p.ImporteMensual))
                .Where(b => b.Spent > b.Limit)
                .ToList(),
            data.Subidas
                .Select(s => new KashPriceIncrease(s.ConceptoNombre ?? "Sin concepto", s.ImporteAnterior, s.ImporteNuevo))
                .ToList());
    }

    /// <summary>Kash guarda la hora del usuario sin zona; si algún día la envía, se respeta.</summary>
    private static DateTime LocalTime(DateTime value, string? timezone)
        => value.Kind == DateTimeKind.Unspecified ? value : UserClock.ToLocal(value.ToUniversalTime(), timezone);
}
