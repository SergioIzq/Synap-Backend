using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Application.Features.Tasks;

/// <summary>
/// Convertir una nota en tarea, igual desde los botones del bot que desde la bandeja
/// (bandeja-y-revision-semanal D3): la tarea toma como título el de la nota o su texto recortado,
/// y el texto como descripción salvo que el título ya lo diga todo. Quien llama guarda la tarea y
/// borra la nota en la misma unidad de trabajo.
/// </summary>
public static class NoteToTaskConversion
{
    public static Result<WorkTask> Build(Note note, AreaId area)
    {
        var title = Shorten(note.Title ?? note.Content, WorkTask.MaxTitleLength);
        return WorkTask.Create(area, title, Description(note.Content, title), null, null, null);
    }

    /// <summary>El mensaje entero como descripción, salvo que el título ya lo diga todo.</summary>
    public static string? Description(string text, string title)
        => string.Equals(text.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase) ? null : Shorten(text, WorkTask.MaxDescriptionLength);

    public static string Shorten(string text, int max)
    {
        var clean = text.Trim();
        return clean.Length <= max ? clean : clean[..(max - 1)] + "…";
    }
}
