using Synap.Domain;

namespace Synap.Application.Features.Kash;

/// <summary>Lee de Kash con el token de un usuario. Solo tiene operaciones de lectura.</summary>
public interface IKashClient
{
    /// <param name="today">La fecha local del usuario.</param>
    Task<KashReadResult> ReadNoticesAsync(string token, DateOnly today, CancellationToken cancellationToken = default);

    /// <summary>La situación general: responde con <see cref="KashPanorama"/>.</summary>
    Task<KashReadResult> ReadOverviewAsync(string token, DateOnly today, CancellationToken cancellationToken = default);

    /// <summary>Lo gastado entre dos días, por categoría y etiquetas: una lista de <see cref="KashGastoCategoria"/>.</summary>
    Task<KashReadResult> ReadSpendingAsync(string token, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>Los objetivos de ahorro: una lista de <see cref="KashAhorro"/>.</summary>
    Task<KashReadResult> ReadGoalsAsync(string token, CancellationToken cancellationToken = default);
}

public abstract record KashReadResult
{
    private KashReadResult()
    {
    }

    public sealed record Ok<T>(T Data) : KashReadResult;

    /// <summary>Kash ha respondido 401.</summary>
    public sealed record TokenRejected : KashReadResult;

    /// <summary><paramref name="Cause"/> va al registro: nunca lleva token ni datos de la respuesta.</summary>
    public sealed record Unavailable(string Cause) : KashReadResult;
}

// La respuesta de GET /api/notificaciones de Kash, solo con los campos que Synap usa. Si falta uno
// sin valor por defecto, la respuesta no se reconoce y Kash cuenta como no disponible.

public sealed record KashNotificaciones(
    IReadOnlyList<KashPresupuesto> Presupuestos,
    IReadOnlyList<KashGastado> GastadoMes,
    IReadOnlyList<KashCargo> Cargos,
    IReadOnlyList<KashSaldo> Saldos,
    IReadOnlyList<KashSubida> Subidas);

public sealed record KashPresupuesto(Guid CategoriaId, decimal ImporteMensual, string? CategoriaNombre = null);

public sealed record KashGastado(Guid CategoriaId, decimal Gastado);

public sealed record KashCargo(DateTime Fecha, decimal Importe, string? Concepto = null);

public sealed record KashSaldo(decimal Minimo, DateTime PrimerNegativo, string? Nombre = null);

public sealed record KashSubida(decimal ImporteAnterior, decimal ImporteNuevo, string? ConceptoNombre = null);

// La respuesta de GET /api/dashboard/completo, con el mismo criterio.

public sealed record KashPanorama(
    KashResumen Resumen,
    IReadOnlyList<KashProgramado> Programados,
    KashRitmo Ritmo,
    IReadOnlyList<KashPresupuesto> Presupuestos,
    IReadOnlyList<KashGastado> GastadoMes,
    IReadOnlyList<KashObjetivo> Objetivos,
    IReadOnlyList<KashPrevision> Prevision);

public sealed record KashResumen(decimal BalanceTotal, decimal IngresosMesActual, decimal GastosMesActual);

/// <summary><paramref name="Tipo"/> es «gasto» o «ingreso».</summary>
public sealed record KashProgramado(DateTime Fecha, string Tipo, decimal Importe, string? Concepto = null);

/// <summary>Lo gastado hasta hoy, la media de los mismos días de los tres meses anteriores y las categorías al alza.</summary>
public sealed record KashRitmo(decimal TotalMes, decimal MediaMismoPeriodo, IReadOnlyList<KashSubidaCategoria> Subidas);

public sealed record KashSubidaCategoria(decimal Actual, decimal Media, string? CategoriaNombre = null);

public sealed record KashObjetivo(decimal ImporteObjetivo, decimal ImporteAhorrado, string? Nombre = null, DateTime? FechaLimite = null);

/// <summary>El saldo previsto de una cuenta a 30 días, con su punto más bajo.</summary>
public sealed record KashPrevision(
    decimal SaldoActual, decimal SaldoMinimo, DateTime FechaMinimo, string? Nombre = null, DateTime? FechaNegativo = null);

/// <summary>
/// Una fila de GET /api/objetivos. Si el ahorro está ligado a una cuenta, lo ahorrado es su saldo.
/// </summary>
public sealed record KashAhorro(Guid Id, decimal ImporteObjetivo, decimal ImporteAhorrado, string? Nombre = null, DateTime? FechaLimite = null);

/// <summary>Una fila de GET /api/dashboard/gastos-categoria; las etiquetas van separadas por comas.</summary>
public sealed record KashGastoCategoria(decimal Total, string? CategoriaNombre = null, string? Etiquetas = null)
{
    public string Category => string.IsNullOrWhiteSpace(CategoriaNombre) ? "Sin categoría" : CategoriaNombre;

    /// <summary>Mismo criterio que Kash: «Inversión» e «Inversiones» mueven dinero, no son gasto.</summary>
    public bool IsInvestment => AreaNames.Key(Category).StartsWith("inversi", StringComparison.Ordinal);
}
