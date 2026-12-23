namespace Synap.Application.Features.Kash;

/// <summary>
/// Dónde está Kash. Lo decide el despliegue, nunca el usuario: si la dirección la escribiera él, el
/// servidor haría peticiones adonde cualquiera indicase (conexion-y-avisos-kash design.md D2).
/// </summary>
public sealed class KashOptions
{
    public const string SectionName = "Kash";

    /// <summary>Raíz de la API, sin «/api». Vacía: la integración no se ofrece.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>La web de Kash, para el enlace «Abrir Kash». Vacía: no hay enlace.</summary>
    public string? WebUrl { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl);
}
