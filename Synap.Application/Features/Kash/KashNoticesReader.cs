using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Synap.Domain;
using Synap.Shared.Application.Interfaces;

namespace Synap.Application.Features.Kash;

/// <summary>
/// Los avisos de Kash de un usuario para su día local, leídos al momento y sin guardarlos
/// (conexion-y-avisos-kash design.md D1 y D6). Es el único sitio que filtra lo que Kash deja al
/// cliente.
/// </summary>
public sealed class KashNoticesReader : KashReader
{
    public KashNoticesReader(
        IKashConnectionRepository connections,
        IKashClient client,
        ISecretProtector protector,
        IOptions<KashOptions> options,
        ILogger<KashNoticesReader> logger)
        : base(connections, client, protector, options, logger)
    {
    }

    /// <param name="forBriefing">
    /// Con true, una conexión sin el ajuste del briefing cuenta como sin conectar y no se lee Kash.
    /// </param>
    public async Task<KashMoney> ReadAsync(
        Guid userId, DateTime nowUtc, string? timezone, bool forBriefing = false, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(userId, cancellationToken) is not { } connection || (forBriefing && !connection.InBriefing))
        {
            return new KashMoney.NotConnected();
        }

        var localNow = UserClock.ToLocal(nowUtc, timezone);
        var read = await ReadAsync(
            connection, nowUtc, token => Client.ReadNoticesAsync(token, DateOnly.FromDateTime(localNow), cancellationToken), cancellationToken);

        return read switch
        {
            KashReadResult.Ok<KashNotificaciones>(var data) => new KashMoney.Ok(Filter(data, localNow, timezone)),
            KashReadResult.TokenRejected => new KashMoney.NeedsReconnect(),
            _ => new KashMoney.Unavailable(),
        };
    }

    internal static KashNotices Filter(KashNotificaciones data, DateTime localNow, string? timezone)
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
    internal static DateTime LocalTime(DateTime value, string? timezone)
        => value.Kind == DateTimeKind.Unspecified ? value : UserClock.ToLocal(value.ToUniversalTime(), timezone);
}
