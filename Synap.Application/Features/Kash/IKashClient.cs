namespace Synap.Application.Features.Kash;

/// <summary>Lee de Kash con el token de un usuario. Solo tiene operaciones de lectura.</summary>
public interface IKashClient
{
    /// <param name="today">La fecha local del usuario.</param>
    Task<KashReadResult> ReadNoticesAsync(string token, DateOnly today, CancellationToken cancellationToken = default);
}

public abstract record KashReadResult
{
    private KashReadResult()
    {
    }

    public sealed record Ok(KashNotificaciones Data) : KashReadResult;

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
