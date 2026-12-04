using System.Globalization;
using Synap.Domain.Capture;
using Synap.Shared.Application.Interfaces;

namespace Synap.Application.Features.Capture;

/// <summary>Lo que hace un botón de una captura (captura-por-telegram design.md D3).</summary>
public enum CaptureAction
{
    /// <summary>Nota → tarea: primero hay que elegir el elemento.</summary>
    ToTask,

    /// <summary>Tarea → nota, al momento.</summary>
    ToNote,

    /// <summary>Muestra los elementos para cambiar de elemento.</summary>
    ChooseElement,

    /// <summary>Elemento elegido para cambiar de elemento.</summary>
    MoveTo,

    /// <summary>Elemento elegido para convertir la nota en tarea.</summary>
    ToTaskIn,

    /// <summary>La nota se queda sin elemento.</summary>
    NoElement,

    /// <summary>Vuelve a los botones principales sin cambiar nada.</summary>
    Back,

    Undo,
}

public sealed record CaptureCallback(CaptureAction Action, long CaptureId, Guid? AreaId);

/// <summary>Lo que se muestra de una captura: su estado actual y los avisos del momento de crearla.</summary>
public sealed record CaptureView(
    CaptureKind Kind,
    string Title,
    string? AreaPath,
    DateOnly? DueDate,
    DateTime? ReminderLocal,
    IReadOnlyList<string> Tags,
    string? Link,
    string? Transcript = null,
    IReadOnlyList<string>? Notices = null);

/// <summary>
/// Textos y botones del bot para las capturas (design.md D7), aparte del envío para poder probarlos
/// sin HTTP. Todo el texto del usuario se escapa: los mensajes van con parse_mode HTML.
/// </summary>
public static class CaptureMessage
{
    public const string Prefix = "cap:";

    public const string UnsupportedMessage = "Por ahora solo admito texto, enlaces y mensajes de voz.";
    public const string VoiceNeedsKeyMessage = "Para transcribir audios necesito tu clave de Groq. Configúrala en Synap, en Configuración.";
    public const string VoiceTooLongMessage = "Ese audio es demasiado largo: el límite es de 5 minutos.";
    public const string VoiceFailedMessage = "No he podido entender el audio. ¿Puedes repetirlo o escribirlo?";
    public const string GoneToast = "Eso ya no existe.";
    public const string UndoneText = "↩️ Deshecho: ya no está en Synap.";

    public const string NoKeyNotice = "⚠️ Guardada sin clasificar: falta tu clave de Groq. Configúrala en Synap, en Configuración.";
    public const string ProviderNotice = "⚠️ Guardada sin clasificar: no he podido clasificarla ahora mismo.";
    public const string TaskWithoutElementNotice = "💡 Parece una tarea, pero no sé en qué elemento va: pulsa «Es una tarea» para elegirlo.";
    public const string ReminderPastNotice = "⚠️ No he puesto el recordatorio: ese momento ya pasó.";

    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    public static string Text(CaptureView view)
    {
        var heading = view.Kind switch
        {
            CaptureKind.Task => "☑️ Tarea creada",
            CaptureKind.Bookmark => "🔖 Marcador guardado",
            _ => "📝 Nota guardada",
        };

        var lines = new List<string> { $"{heading}: <b>{Escape(view.Title)}</b>" };
        if (view.AreaPath is not null)
        {
            lines.Add($"📁 {Escape(view.AreaPath)}");
        }
        else if (view.Kind != CaptureKind.Task)
        {
            lines.Add("📁 Sin elemento");
        }

        if (view.DueDate is { } due)
        {
            lines.Add($"📅 Fecha límite: {due.ToString("dddd d 'de' MMMM", Spanish)}");
        }

        if (view.ReminderLocal is { } reminder)
        {
            lines.Add($"🔔 Te aviso el {reminder.ToString("dddd d 'de' MMMM 'a las' HH:mm", Spanish)}");
        }

        if (view.Tags.Count > 0)
        {
            lines.Add("🏷️ " + string.Join(" ", view.Tags.Select(t => "#" + Escape(t))));
        }

        if (view.Transcript is not null)
        {
            lines.Add($"🎙️ «{Escape(view.Transcript)}»");
        }

        foreach (var notice in view.Notices ?? [])
        {
            lines.Add(notice);
        }

        if (view.Link is not null)
        {
            lines.Add($"<a href=\"{view.Link}\">Abrir en Synap</a>");
        }

        return string.Join("\n", lines);
    }

    /// <summary>Convertir, cambiar de elemento y deshacer; un marcador no se convierte.</summary>
    public static IReadOnlyList<TelegramButton> Buttons(long captureId, CaptureKind kind)
    {
        var buttons = new List<TelegramButton>();
        if (kind == CaptureKind.Note)
        {
            buttons.Add(new("☑️ Es una tarea", Data(CaptureAction.ToTask, captureId)));
        }
        else if (kind == CaptureKind.Task)
        {
            buttons.Add(new("📝 Es una nota", Data(CaptureAction.ToNote, captureId)));
        }

        buttons.Add(new("📁 Cambiar elemento", Data(CaptureAction.ChooseElement, captureId)));
        buttons.Add(new("↩️ Deshacer", Data(CaptureAction.Undo, captureId)));
        return buttons;
    }

    /// <summary>
    /// Los elementos que se ofrecen (como mucho 8, los más usados primero). <paramref name="action"/>
    /// es <see cref="CaptureAction.MoveTo"/> o <see cref="CaptureAction.ToTaskIn"/>; al mover una
    /// nota se ofrece además «Sin elemento».
    /// </summary>
    public static IReadOnlyList<TelegramButton> ElementPicker(
        long captureId, CaptureAction action, IReadOnlyList<CaptureElementOption> elements, bool offerNoElement)
    {
        var buttons = elements.Select(e => new TelegramButton("📁 " + Shorten(e.Path), Data(action, captureId, e.Id))).ToList();
        if (offerNoElement)
        {
            buttons.Add(new("Sin elemento", Data(CaptureAction.NoElement, captureId)));
        }

        buttons.Add(new("← Volver", Data(CaptureAction.Back, captureId)));
        return buttons;
    }

    public static string Data(CaptureAction action, long captureId, Guid? areaId = null)
    {
        var code = action switch
        {
            CaptureAction.ToTask => "t",
            CaptureAction.ToNote => "n",
            CaptureAction.ChooseElement => "m",
            CaptureAction.MoveTo => "e",
            CaptureAction.ToTaskIn => "te",
            CaptureAction.NoElement => "0",
            CaptureAction.Back => "b",
            _ => "u",
        };

        // El Guid sin guiones (32 caracteres) para no pasar de los 64 bytes de callback_data.
        return areaId is { } area ? $"{Prefix}{code}:{captureId}:{area:N}" : $"{Prefix}{code}:{captureId}";
    }

    /// <summary>Null para cualquier dato que no sea de una captura o esté mal formado.</summary>
    public static CaptureCallback? Parse(string? data)
    {
        if (data is null || !data.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var parts = data[Prefix.Length..].Split(':');
        if (parts.Length is < 2 or > 3 || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        CaptureAction? action = parts[0] switch
        {
            "t" => CaptureAction.ToTask,
            "n" => CaptureAction.ToNote,
            "m" => CaptureAction.ChooseElement,
            "e" => CaptureAction.MoveTo,
            "te" => CaptureAction.ToTaskIn,
            "0" => CaptureAction.NoElement,
            "b" => CaptureAction.Back,
            "u" => CaptureAction.Undo,
            _ => null,
        };

        var needsArea = action is CaptureAction.MoveTo or CaptureAction.ToTaskIn;
        if (action is null || needsArea != (parts.Length == 3))
        {
            return null;
        }

        if (!needsArea)
        {
            return new CaptureCallback(action.Value, id, null);
        }

        return Guid.TryParseExact(parts[2], "N", out var areaId) ? new CaptureCallback(action.Value, id, areaId) : null;
    }

    private static string Shorten(string path) => path.Length <= 40 ? path : "…" + path[^39..];

    public static string Escape(string text)
        => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}
