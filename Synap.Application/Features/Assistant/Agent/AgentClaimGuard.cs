using Synap.Domain;

namespace Synap.Application.Features.Assistant.Agent;

/// <summary>
/// The wording of the check that stops an answer from asserting an action the system never
/// performed (observable-failures design.md Decision 4, specs/ai-assistant "An answer never
/// claims an action it did not perform").
///
/// The claim is detected by asking the model, not by matching patterns: a phrasing the patterns
/// miss is delivered as true, which is the failure this exists to stop. The patterns of
/// <see cref="AgentClaimSignals"/> only decide whether asking is worth a request.
/// </summary>
public static class AgentClaimGuard
{
    /// <summary>A yes/no classification, deliberately not a rewrite: the answer's text is never touched here.</summary>
    public const string ClassifierInstructions =
        "You classify one message. Answer with a single word, YES or NO, and nothing else. "
        + "You are given the actions that were really performed. "
        + "Answer YES when the message states, as something already done or settled, that a note was created or written down, "
        + "that tags were added to a note, that a fact was remembered or saved, that a task was created, completed, changed or deleted, "
        + "or that a reminder or alert was set "
        + "(including promising to remind or alert the user later), and that action is not among the performed ones. "
        + "Answer NO for anything else: questions, answers about the user's notes or existing tasks, a proposed plan, offers to do something, "
        + "things stated as still to be done, saying that something could not be done, or claiming only performed actions.";

    /// <summary>
    /// What the user reads when the claim could not be made true. Fixed text, not the model's:
    /// its own wording is exactly what cannot be trusted at this point.
    /// </summary>
    public const string CouldNotDoItMessage = "No he podido hacerlo. " + DoItYourself;

    private const string DoItYourself =
        "Puedes hacerlo tú desde la aplicación: crear una nota o etiquetarla desde la nota, "
        + "las tareas desde su ámbito, los recordatorios desde Recordatorios, y lo que quieres que recuerde de ti desde Configuración > Memoria.";

    public static string ClassifierQuestion(string answer, IReadOnlyList<AssistantAction> written)
        => $"Performed actions: {Names(written, "none", English)}\n\nMessage:\n{answer}";

    /// <summary>
    /// What the model is told when it claimed an action it never requested: the claim is false as
    /// things stand, and the tools are offered again so it can make it true.
    /// </summary>
    public static string RetryInstruction(IReadOnlyList<AssistantAction> written)
        => (written.Count == 0
                ? "Your last message says an action was done, but you requested no action, so nothing was done and the user would be misled. "
                : $"Your last message says an action was done, but the only actions performed were: {Names(written, "none", English)}. "
                  + "Do not repeat those. Anything else was not done and the user would be misled. ")
            + "If the user asked for it, call the tool that does it now. If they did not ask for it, "
            + "or you cannot do it, say so plainly instead of saying it is done.";

    /// <summary>El texto que sustituye a la afirmación, sin negar lo que sí se ha hecho.</summary>
    public static string NotDoneMessage(IReadOnlyList<AssistantAction> written)
        => written.Count == 0
            ? CouldNotDoItMessage
            : $"Solo he podido hacer una parte: {Names(written, string.Empty, Spanish)}. El resto no está hecho. {DoItYourself}";

    /// <summary>
    /// Lo que se añade cuando no se puede comprobar la respuesta (optimizar-asistente design.md D3).
    /// Es cierto siempre: sale de las acciones registradas.
    /// </summary>
    public static string Clarification(IReadOnlyList<AssistantAction> written)
        => written.Count == 0
            ? "Aclaración: no he creado ni guardado nada."
            : $"Aclaración: lo único que he hecho es {Names(written, string.Empty, Spanish)}.";

    /// <summary>
    /// The explicit yes or no; null when the classifier answered anything else, which counts as a
    /// check that could not be made.
    /// </summary>
    public static bool? ClaimsAnAction(string? classification)
    {
        var word = new string((classification ?? string.Empty).Trim().TrimStart('*', '"', '\'').TakeWhile(char.IsLetter).ToArray());
        return word.ToLowerInvariant() switch
        {
            "yes" or "si" or "sí" => true,
            "no" => false,
            _ => null,
        };
    }

    private static string Names(IReadOnlyList<AssistantAction> written, string none, Func<AssistantActionType, string> name)
    {
        var names = written.Select(a => name(a.Type)).Distinct().ToList();
        return names.Count == 0 ? none : string.Join(", ", names);
    }

    private static string English(AssistantActionType type) => type switch
    {
        AssistantActionType.NoteCreated => "note created",
        AssistantActionType.TagsAdded => "tags added to a note",
        AssistantActionType.MemorySaved => "fact remembered",
        AssistantActionType.ReminderCreated => "reminder set",
        AssistantActionType.TaskCreated => "task created",
        _ => type.ToString(),
    };

    private static string Spanish(AssistantActionType type) => type switch
    {
        AssistantActionType.NoteCreated => "crear una nota",
        AssistantActionType.TagsAdded => "añadir etiquetas",
        AssistantActionType.MemorySaved => "recordar un dato",
        AssistantActionType.ReminderCreated => "poner un recordatorio",
        AssistantActionType.TaskCreated => "crear una tarea",
        _ => type.ToString(),
    };
}
