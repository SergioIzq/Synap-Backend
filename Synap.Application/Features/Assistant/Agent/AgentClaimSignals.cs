using Synap.Domain;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Synap.Application.Features.Assistant.Agent;

/// <summary>
/// Palabras que hacen sospechar que una respuesta anuncia una acción (optimizar-asistente design.md
/// D1 y D2). Solo deciden si merece la pena gastar una petición en comprobarlo: quien decide si la
/// respuesta presume de algo sigue siendo el modelo. Por eso las listas son amplias: una coincidencia
/// de más cuesta una petición y una de menos puede dejar pasar una afirmación falsa.
/// </summary>
public static class AgentClaimSignals
{
    private const AssistantActionType Note = AssistantActionType.NoteCreated;
    private const AssistantActionType Tag = AssistantActionType.TagsAdded;
    private const AssistantActionType Memory = AssistantActionType.MemorySaved;
    private const AssistantActionType Reminder = AssistantActionType.ReminderCreated;

    private const AssistantActionType NewTask = AssistantActionType.TaskCreated;

    private static readonly AssistantActionType[] Any = [Note, Tag, Memory, Reminder, NewTask];

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;

    /// <summary>
    /// <paramref name="Types"/> son las acciones que darían por buena la señal: basta una. Con más de
    /// una, el verbo es ambiguo («guardado») y manda el objeto que nombre la misma frase.
    /// </summary>
    private sealed record Signal(Regex Pattern, AssistantActionType[] Types);

    // Todo se compara sin tildes ni mayúsculas (Normalize): los patrones se escriben igual.

    private static readonly Signal[] Requests =
    [
        S(@"\b(apunta|anota|registra|guarda|memoriza)(me|lo|la|los|las|melo|mela|melos|melas)?\b", Note, Memory, NewTask),
        S(@"\b(apuntar|anotar|registrar|guardar|memorizar)(me|lo|la|los|las|melo|mela|melos|melas)?\b", Note, Memory, NewTask),
        S(@"\b(apuntes|anotes|registres|guardes|memorices|toma nota|tomes nota|ten en cuenta|tengas en cuenta)\b", Note, Memory, NewTask),
        S(@"\b(crea|crear|crees|anade|anadir|anadas|agrega|agregar|agregues|escribe|escribir|escribas)(me|le|lo|la|los|las|melo|mela)?\b", Any),
        S(@"\b(haz|hacer|hagas|pon|poner|pongas|mete|meter|metas|programa|programar|programes)(me|le|lo|la|melo|mela|selo|sela)?\b[^.!?\n]{0,40}\b(notas?|etiquetas?|tags?|recordatorios?|avisos?|alarmas?|tareas?)\b", Any),
        S(@"\b(etiqueta|etiquetar|etiquetes)(me|lo|la|los|las|melo|mela)\b|\b(etiquetar|etiquetes)\b|(^|[,.;:!?]\s*|\b(y|puedes|por favor)\s+)etiqueta\b", Tag),
        S(@"\brecuerdes?\b|\brecuerda\b|\brecordar\b", Memory, Reminder),
        S(@"\b(recuerda|recordar)(me|nos)(lo|la|los|las)?\b|\bme recuerd(a|as|es)\b", Reminder),
        S(@"\b(avisa|avisar)(me|nos)(lo|la)?\b|\bme avis(a|as|es)\b|\bno (me )?(dejes|olvides)\b|\bdespiertame\b", Reminder),
        S(@"\b(hazlo|hazla|hazlos|adelante|do it|go ahead)\b", Any),
        // «Sí» a una acción que el asistente acaba de ofrecer; más largo ya puede ser un condicional.
        S(@"^\W*(si|vale|ok|okay|claro|venga|dale|yes|yep|sure)\b\W*(\w+\W*){0,3}$", Any),
        S(@"\b(remind me|alert me|notify me|wake me|(set|create|add) (me )?(a |an |the )?(reminder|alarm|alert))\b", Reminder),
        S(@"\b(remember (that|this|i|my)|keep in mind)\b", Memory, Reminder),
        S(@"\b(write (this |that |it )?down|note (this |that |it )?down|jot|take (a )?note|save|store)\b", Note, Memory, NewTask),
        S(@"\b(create|add|make me|make a note)\b", Any),
        S(@"(^|[,.;:!?]\s*|\b(and|please|you)\s+)(tag|label)\b", Tag),
    ];

    private const string Done =
        "cread[oa]s?|anadid[oa]s?|agregad[oa]s?|apuntad[oa]s?|anotad[oa]s?|guardad[oa]s?|registrad[oa]s?|escrit[oa]s?|hech[oa]s?|puest[oa]s?|"
        + "memorizad[oa]s?|recordad[oa]s?|programad[oa]s?|configurad[oa]s?|establecid[oa]s?|activad[oa]s?|fijad[oa]s?|agendad[oa]s?|list[oa]s?";

    private static readonly Signal[] Claims =
    [
        // «He creado», «te lo he apuntado», «hemos guardado», «se ha añadido», «ha quedado puesto».
        S($@"\b(he|hemos|ha|han)( (sido|quedado|dejado))?( \w+)?( \w+)? ({Done})\b", Any),
        S($@"\b(queda|quedan|quedo|quedaron|esta|estan|dejo|tienes|tendras)( ya)?( \w+)?( \w+)? ({Done})\b(?! (en|sobre|de|que|por|como)\b)", Any),
        S($@"\b(ya )(esta|estan|tienes|queda|quedan)\b", Any),
        // La respuesta que empieza por el participio, o una frase que solo dice eso: «Apuntado.», «¡Hecho!».
        S($@"(^|[.!?:\n]\s*)\W*({Done})\b(?=\s*([.!,;:\n]|$))", Any),
        // Etiquetar solo puede ser eso: la nota que nombre la frase ya existía.
        S(@"\betiquetad[oa]s?\b(?<=\b(he|hemos|ha|han|queda|quedan|esta|estan)( ya)?( \w+)?( \w+)? etiquetad[oa]s?)|(^|[.!?:\n]\s*)\W*etiquetad[oa]s?\b|\betiquete\b", Tag),
        // «Nota creada», «Recordatorio puesto para el lunes».
        S($@"\b(nota|etiquetas?|recordatorio|aviso|alarma|memoria|dato|tareas?) ({Done})\b", Any),
        // Pretérito: «creé la nota», «guardé eso»; con «tu apunte» o «un apunte» es un sustantivo.
        S(@"(?<!\b(el|un|tu|mi|su|este|ese|cada|del|al|algun|que) )\b(cree|anadi|agregue|apunte|anote|guarde|registre|puse|programe|memorice)\b", Any),
        // Presente que se da por hecho: «lo apunto», «te la guardo», «me lo anoto».
        S(@"\b(lo|la|los|las) (apunto|anoto|guardo|registro|memorizo)\b|\btomo nota\b|\btomada nota\b|\btome nota\b", Note, Memory, NewTask),
        S(@"\b(lo|la|los|las) (creo|anado|agrego|pongo|etiqueto|programo)\b|\bte (creo|pongo|programo)\b", Any),
        S(@"\b(lo )?(tendre|tengo) en cuenta\b|\b(lo|me) (recordare|acordare)\b|\bno (lo |se me )?olvidare?\b|\blo recuerdo\b", Memory),
        S(@"\bte (lo |la )?(recuerdo|recordare|aviso|avisare|despertare|notificare|recordaremos|avisaremos)\b|\b(recibiras|te llegara|te saltara|sonara)\b", Reminder),
        S(@"\b(voy|vamos) a (recordarte|avisarte|notificarte)", Reminder),
        // Cambiar o completar algo que ya existe: el asistente no puede, así que ninguna acción lo da por bueno.
        S(@"\b(he|hemos|ha|han|queda|quedan|esta|estan)( ya)?( \w+)?( \w+)? (marcad|completad|terminad|movid|cambiad|actualizad|modificad|borrad|eliminad)[oa]s?\b"),
        S(@"\b(i|we)( have|'ve|’ve)?( just| also| now| already)* (marked|completed|moved|changed|updated|deleted|removed)\b"),
        // Inglés.
        S(@"\b(i|we)( have|'ve|’ve)?( just| also| now| already)* (created|added|saved|noted|written|wrote|tagged|labell?ed|set|scheduled|stored|remembered|recorded|made|put)\b", Any),
        S(@"\b(has|have) been( \w+)? (created|added|saved|noted|written|tagged|labell?ed|set|scheduled|stored|recorded)\b", Any),
        S(@"\b(note|tags?|reminder|alert|alarm|memory|tasks?)( is| are|'s)?( now| all)? (created|added|saved|set|scheduled|stored)\b", Any),
        S(@"\bi( will|'ll|’ll) (remind|alert|notify|wake) you\b|\byou( will|'ll|’ll) (get|receive) (a |an )?(reminder|alert|notification)\b", Reminder),
        S(@"\bi( will|'ll|’ll) (remember|keep)\b", Memory),
        S(@"(^|[.!?:\n]\s*)\W*(done|saved|noted|created|added|tagged|all set|scheduled)\b", Any),
    ];

    private static readonly Signal[] Objects =
    [
        // «En tu nota», «a la nota»: ahí la nota es el destino, no lo que se ha creado.
        S(@"(?<!\b(a|en|de|sobre|etiquetad[oa]s?|to|in|on|from|about|tagged) ((la|las|tu|tus|esa|esta|esas|estas|the|your|that|this) )?)\b(notas?|notes?|apuntes?)\b", Note),
        S(@"\b(etiquetas?|etiquetad[oa]s?|etiquetar|etiquete|tags?|tagged|labels?|labell?ed)\b", Tag),
        S(@"\b(recordatorios?|avisos?|alarmas?|reminders?|alerts?|alarms?)\b", Reminder),
        // «Un recordatorio para la tarea», «la lista de tareas»: ahí tampoco es lo que se ha creado.
        S(@"(?<!\b(a|en|de|sobre|para|to|in|on|from|about|for) ((la|las|tu|tus|esa|esta|esas|estas|the|your|that|this) )?)\b(tareas?|tasks?)\b", NewTask),
        S(@"\b(memoria|memorizad[oa]s?|memory)\b", Memory),
    ];

    private static readonly Regex Sentences = new(@"(?<=[.!?\n])\s+", Options);

    private static Signal S(string pattern, params AssistantActionType[] types) => new(new Regex(pattern, Options), types);

    /// <summary>
    /// Si la pregunta pide, o la respuesta anuncia, una acción que escribe y que no está entre las
    /// realizadas. Una lectura no da por buena ninguna, y una acción tampoco da por buena otra de
    /// distinto tipo.
    /// </summary>
    public static UnbackedSignals Unbacked(string question, string answer, IReadOnlyList<AssistantAction> actions)
    {
        var performed = Performed(actions);
        return new(HasUnbacked(question, Requests, performed), HasUnbacked(answer, Claims, performed));
    }

    /// <summary>Las acciones que escriben; leer el calendario, el diario o las tareas, o proponer un plan, no lo es.</summary>
    public static IReadOnlyList<AssistantAction> Written(IReadOnlyList<AssistantAction> actions)
        => [.. actions.Where(a => Any.Contains(a.Type))];

    private static HashSet<AssistantActionType> Performed(IReadOnlyList<AssistantAction> actions)
    {
        var performed = Written(actions).Select(a => a.Type).ToHashSet();
        // Una nota creada con sus etiquetas también las ha puesto.
        if (actions.Any(a => a.Type == Note && a.Tags is { Count: > 0 }))
        {
            performed.Add(Tag);
        }

        return performed;
    }

    private static bool HasUnbacked(string text, Signal[] signals, HashSet<AssistantActionType> performed)
    {
        foreach (var sentence in Sentences.Split(Normalize(text)))
        {
            foreach (var signal in signals)
            {
                if (!signal.Pattern.IsMatch(sentence))
                {
                    continue;
                }

                if (signal.Types.Length > 1)
                {
                    // «He creado la nota y el recordatorio»: cada objeto nombrado tiene que estar hecho.
                    var named = Objects.Where(o => o.Pattern.IsMatch(sentence)).Select(o => o.Types[0]).ToList();
                    if (named.Count > 0)
                    {
                        if (named.Exists(t => !performed.Contains(t)))
                        {
                            return true;
                        }

                        continue;
                    }
                }

                if (!signal.Types.Any(performed.Contains))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Minúsculas y sin marcas diacríticas: el modelo y el usuario escriben con y sin tildes.</summary>
    private static string Normalize(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var character in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(char.ToLowerInvariant(character));
            }
        }

        // El énfasis de Markdown separa palabras que se leen seguidas: «he **creado** la nota».
        return plain.ToString().Replace("*", string.Empty).Replace("_", string.Empty).Trim();
    }
}

/// <summary>Dónde aparece la señal de una acción que no se ha realizado.</summary>
public readonly record struct UnbackedSignals(bool InQuestion, bool InAnswer)
{
    public bool Any => InQuestion || InAnswer;
}
