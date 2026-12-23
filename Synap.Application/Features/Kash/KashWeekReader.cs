using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Synap.Domain;
using Synap.Shared.Application.Interfaces;

namespace Synap.Application.Features.Kash;

public sealed record KashCategoryChange(string Category, decimal Current, decimal Previous);

/// <summary>Una categoría que Kash señala al alza: lo gastado este mes hasta hoy y su media.</summary>
public sealed record KashRisingCategory(string Category, decimal Spent, decimal Usual);

public sealed record KashUpcomingCharge(string Concept, decimal Amount, DateOnly Day);

/// <summary>El paso «Dinero» de la revisión (specs/revision-semanal). Se calcula al momento y no se guarda.</summary>
public sealed record KashWeek(
    decimal LastDays,
    decimal PreviousDays,
    IReadOnlyList<KashCategoryChange> Changes,
    decimal MonthSpent,
    decimal MonthUsual,
    IReadOnlyList<KashAccountAtRisk> Accounts,
    IReadOnlyList<KashExceededBudget> Budgets,
    IReadOnlyList<KashRisingCategory> RisingCategories,
    IReadOnlyList<KashPriceIncrease> PriceIncreases,
    IReadOnlyList<KashUpcomingCharge> Charges)
{
    /// <summary>Lo que pide mirarlo; los próximos cargos y las comparaciones solo informan (design.md D3).</summary>
    public int Points => Accounts.Count + Budgets.Count + RisingCategories.Count + PriceIncreases.Count;
}

/// <summary>El resultado de <see cref="KashWeekReader"/>. Un fallo nunca lleva un resumen a medias.</summary>
public abstract record KashWeekResult
{
    private KashWeekResult()
    {
    }

    public sealed record NotConnected : KashWeekResult;

    public sealed record NeedsReconnect : KashWeekResult;

    public sealed record Unavailable : KashWeekResult;

    public sealed record Ok(KashWeek Week) : KashWeekResult;
}

/// <summary>Compone el paso «Dinero» con cuatro lecturas de Kash a la vez (dinero-en-revision-semanal design.md).</summary>
public sealed class KashWeekReader : KashReader
{
    private const int Days = 7;
    private const int MaxChanges = 3;

    public KashWeekReader(
        IKashConnectionRepository connections,
        IKashClient client,
        ISecretProtector protector,
        IOptions<KashOptions> options,
        ILogger<KashWeekReader> logger)
        : base(connections, client, protector, options, logger)
    {
    }

    public async Task<KashWeekResult> ReadAsync(
        Guid userId, DateTime nowUtc, string? timezone, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(userId, cancellationToken) is not { } connection)
        {
            return new KashWeekResult.NotConnected();
        }

        var localNow = UserClock.ToLocal(nowUtc, timezone);
        return await ReadAsync(connection, nowUtc, token => ReadAllAsync(token, localNow, timezone, cancellationToken), cancellationToken) switch
        {
            KashReadResult.Ok<KashWeek>(var week) => new KashWeekResult.Ok(week),
            KashReadResult.TokenRejected => new KashWeekResult.NeedsReconnect(),
            _ => new KashWeekResult.Unavailable(),
        };
    }

    private async Task<KashReadResult> ReadAllAsync(
        string token, DateTime localNow, string? timezone, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(localNow);
        var reads = await Task.WhenAll(
            Client.ReadNoticesAsync(token, today, cancellationToken),
            Client.ReadOverviewAsync(token, today, cancellationToken),
            Client.ReadSpendingAsync(token, today.AddDays(1 - Days), today, cancellationToken),
            Client.ReadSpendingAsync(token, today.AddDays(1 - (2 * Days)), today.AddDays(-Days), cancellationToken));

        if (reads is not
            [
                KashReadResult.Ok<KashNotificaciones>(var notifications),
                KashReadResult.Ok<KashPanorama>(var overview),
                KashReadResult.Ok<IReadOnlyList<KashGastoCategoria>>(var current),
                KashReadResult.Ok<IReadOnlyList<KashGastoCategoria>>(var previous),
            ])
        {
            return reads.FirstOrDefault(r => r is KashReadResult.TokenRejected)
                ?? reads.FirstOrDefault(r => r is KashReadResult.Unavailable)
                ?? new KashReadResult.Unavailable("respuesta no reconocida");
        }

        var notices = KashNoticesReader.Filter(notifications, localNow, timezone);
        var (now, before) = (ByCategory(current), ByCategory(previous));
        return new KashReadResult.Ok<KashWeek>(new KashWeek(
            now.Values.Sum(c => c.Total),
            before.Values.Sum(c => c.Total),
            now.Keys.Union(before.Keys)
                .Select(key => new KashCategoryChange(
                    (now.GetValueOrDefault(key) ?? before[key]).Name,
                    now.GetValueOrDefault(key)?.Total ?? 0,
                    before.GetValueOrDefault(key)?.Total ?? 0))
                .Where(c => c.Current != c.Previous)
                .OrderByDescending(c => Math.Abs(c.Current - c.Previous))
                .ThenBy(c => c.Category, StringComparer.Ordinal)
                .Take(MaxChanges)
                .ToList(),
            overview.Ritmo.TotalMes,
            overview.Ritmo.MediaMismoPeriodo,
            notices.Accounts,
            notices.Budgets,
            overview.Ritmo.Subidas
                .Select(s => new KashRisingCategory(
                    string.IsNullOrWhiteSpace(s.CategoriaNombre) ? "Sin categoría" : s.CategoriaNombre, s.Actual, s.Media))
                .ToList(),
            notices.PriceIncreases,
            // Kash manda los de hoy desde las 00:00 y más allá de la semana: aquí, los que faltan de estos 7 días.
            overview.Programados
                .Where(p => p.Tipo == "gasto")
                .Select(p => (Charge: p, At: KashNoticesReader.LocalTime(p.Fecha, timezone)))
                .Where(p => p.At > localNow && DateOnly.FromDateTime(p.At) < today.AddDays(Days))
                .OrderBy(p => p.At)
                .Select(p => new KashUpcomingCharge(
                    p.Charge.Concepto ?? "Sin concepto", p.Charge.Importe, DateOnly.FromDateTime(p.At)))
                .ToList()));
    }

    private sealed record CategoryTotal(string Name, decimal Total);

    /// <summary>Mismo criterio que Kash: invertir mueve dinero, no es gasto.</summary>
    private static Dictionary<string, CategoryTotal> ByCategory(IReadOnlyList<KashGastoCategoria> rows)
        => rows.Where(r => !r.IsInvestment)
            .GroupBy(r => AreaNames.Key(r.Category))
            .ToDictionary(g => g.Key, g => new CategoryTotal(g.First().Category, g.Sum(r => r.Total)));
}
