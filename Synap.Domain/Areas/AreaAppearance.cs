using System.Globalization;
using System.Text;

namespace Synap.Domain;

/// <summary>
/// Los conjuntos cerrados de colores e iconos de un elemento (ambitos-y-tareas design.md D7). La
/// web los define con los mismos nombres; aquí solo se valida que el valor recibido sea uno de
/// ellos, para que la base nunca guarde algo que la web no sepa pintar.
/// </summary>
public static class AreaAppearance
{
    public static readonly IReadOnlySet<string> Colors = new HashSet<string>(StringComparer.Ordinal)
    {
        "slate", "red", "orange", "amber", "green", "teal", "sky", "blue", "indigo", "violet", "pink",
    };

    /// <summary>Nombres de PrimeIcons sin el prefijo `pi-`.</summary>
    public static readonly IReadOnlySet<string> Icons = new HashSet<string>(StringComparer.Ordinal)
    {
        "folder", "briefcase", "building", "book", "graduation-cap", "home", "user", "users", "heart",
        "star", "flag", "code", "desktop", "mobile", "globe", "wallet", "shopping-cart", "car",
        "calendar", "bolt", "palette", "camera", "music", "sun",
    };

    /// <summary>Null o vacío es «sin color»; cualquier otro valor tiene que estar en la paleta.</summary>
    public static bool IsValidColor(string? color) => color is null || Colors.Contains(color);

    public static bool IsValidIcon(string? icon) => icon is null || Icons.Contains(icon);
}

/// <summary>
/// La clave con la que se comparan los nombres de hermanos: sin distinguir mayúsculas ni acentos
/// (specs/ambitos «Nombre repetido entre hermanos»). Se guarda en su propia columna para que el
/// índice único la haga cumplir.
/// </summary>
public static class AreaNames
{
    public static string Key(string name)
    {
        var decomposed = name.Trim().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }
}
