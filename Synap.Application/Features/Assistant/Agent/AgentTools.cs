using Synap.Application.Features.Kash;
using Synap.Domain;
using System.Text.Json;

namespace Synap.Application.Features.Assistant.Agent;

/// <summary>
/// The tools offered to the model (assistant-agent-foundations design.md Decision 2). There are
/// deliberately no destructive ones: nothing here deletes or overwrites (specs/ai-assistant
/// "Assistant actions are non-destructive").
/// </summary>
internal static class AgentTools
{
    public const string SearchNotes = "search_notes";
    public const string ReadNote = "read_note";
    public const string CreateNote = "create_note";
    public const string AddTags = "add_tags";
    public const string Remember = "remember";
    public const string SetReminder = "set_reminder";
    public const string GetCalendarEvents = "get_calendar_events";
    public const string ReadJournal = "read_journal";
    public const string ListTasks = "list_tasks";
    public const string CreateTask = "create_task";
    public const string ProposePlan = "propose_plan";
    public const string GetFinances = "get_finances";

    public const int MaxSearchLimit = 8;

    /// <summary>Eventos que se leen del proveedor en una consulta, antes de filtrar por `query`.</summary>
    public const int MaxCalendarEventsRead = 100;

    /// <summary>Eventos que se devuelven al modelo en una consulta.</summary>
    public const int MaxCalendarEventsShown = 25;

    /// <summary>La descripción de un evento se recorta: la escribe quien manda la invitación (design.md Decisión 10).</summary>
    public const int MaxEventDescriptionChars = 500;

    /// <summary>Entradas de diario que se devuelven al modelo en una lectura (diario design.md D4).</summary>
    public const int MaxJournalEntries = 31;

    /// <summary>Texto de diario que se devuelve al modelo en una lectura, sumando todas las entradas.</summary>
    public const int MaxJournalChars = 12_000;

    /// <summary>Tareas pendientes que se devuelven al modelo en una lectura; el total se dice aparte.</summary>
    public const int MaxTasksShown = 25;

    public static readonly IReadOnlyList<AgentTool> All =
    [
        Tool(SearchNotes,
            "Search the user's notes by meaning and by exact words. Returns short snippets; use read_note to see a whole note.",
            """
            {"type": "object", "additionalProperties": false, "required": ["query"], "properties": {
              "query": {"type": "string", "description": "What to look for, in the user's language."},
              "limit": {"type": "integer", "minimum": 1, "maximum": 8, "description": "How many notes to return (default 5)."}
            }}
            """),
        Tool(ReadNote,
            "Read one of the user's notes in full, by the id a search returned.",
            """
            {"type": "object", "additionalProperties": false, "required": ["note_id"], "properties": {
              "note_id": {"type": "string"}
            }}
            """),
        Tool(CreateNote,
            "Create a new note for the user. Only when they ask you to write something down.",
            """
            {"type": "object", "additionalProperties": false, "required": ["title", "content"], "properties": {
              "title": {"type": "string"},
              "content": {"type": "string"},
              "type": {"type": "string", "enum": ["Text", "Code"], "description": "Code for a code snippet; Text otherwise (default)."},
              "tags": {"type": "array", "items": {"type": "string"}, "maxItems": 10, "description": "Tag names without #."}
            }}
            """),
        Tool(AddTags,
            "Add tags to one of the user's existing notes. Only when they ask for it.",
            """
            {"type": "object", "additionalProperties": false, "required": ["note_id", "tags"], "properties": {
              "note_id": {"type": "string"},
              "tags": {"type": "array", "items": {"type": "string"}, "minItems": 1, "maxItems": 10, "description": "Tag names without #."}
            }}
            """),
        Tool(Remember,
            "Save a fact about the user to their memory. Only when they explicitly ask you to remember something.",
            """
            {"type": "object", "additionalProperties": false, "required": ["text"], "properties": {
              "text": {"type": "string", "maxLength": 200, "description": "The fact, short, in the user's words."}
            }}
            """),
        // "when" takes the user's own words instead of a computed instant: resolving the moment
        // was the only arithmetic any tool asked of the model, and the only tool it would not
        // call (observable-failures design.md Decision 5). Synap resolves it - see ReminderWording.
        Tool(SetReminder,
            "Remind the user about something, through Telegram: at a moment they name, or some time before an event of "
            + "their calendar. Only when they ask to be reminded or warned about something - never on your own initiative. "
            + "For a reminder relative to an event, first find it with get_calendar_events and pass its id as event_id.",
            """
            {"type": "object", "additionalProperties": false, "required": ["text"], "properties": {
              "text": {"type": "string", "maxLength": 500, "description": "What to remind them of, short, in their own words."},
              "when": {"type": "string", "description": "Required unless \"event\" is given. In the user's own words and nothing else. Without event_id, the moment: \"hoy a las 20:20\", \"el viernes\", \"mañana a las 8\", \"en dos semanas\". With event_id, how long before the event: \"una hora antes\", \"media hora antes\", \"el día antes\". Do not work out a date, an hour or a timezone - copy what they said."},
              "event_id": {"type": "string", "description": "The id (e1, e2...) of an event get_calendar_events returned in this conversation turn, when the reminder is relative to it."},
              "note_id": {"type": "string", "description": "A note of theirs the reminder is about, by the id a search returned. Only when the reminder really is about that note."},
              "recurrence": {"type": "string", "description": "For a repeating reminder: \"daily\", \"weekly:<0-6>\" (0 = Monday) or \"monthly:<1-28>\". Leave out for a one-off, and always with event_id."}
            }}
            """),
        // El intervalo con las palabras del usuario, como el `when` de set_reminder: lo resuelve
        // CalendarRangeWording (calendar-integration design.md Decisión 6). Se ofrece siempre, haya
        // o no calendario, para que el modelo no responda inventando.
        Tool(GetCalendarEvents,
            "Read the events of the user's calendar in a period. Read-only: you cannot create, change or delete events. "
            + "Use it whenever the user asks what they have on, when something is, or before setting a reminder relative "
            + "to an event. Each event comes with a short id (e1, e2...) that set_reminder accepts as event_id.",
            """
            {"type": "object", "additionalProperties": false, "required": ["range"], "properties": {
              "range": {"type": "string", "description": "The period in the user's own words and nothing else: \"hoy\", \"mañana\", \"el viernes\", \"esta semana\", \"la semana que viene\", \"este mes\", \"próximos 30 días\". Do not work out dates yourself. To find the next occurrence of something, use \"próximos 30 días\" with a query."},
              "query": {"type": "string", "description": "Optional words that must appear in the event title, e.g. \"sprint\" or \"dentista\"."},
              "area": {"type": "string", "description": "Only when the user names one of their life areas (ámbitos), e.g. \"Montrel\", \"Universidad\" or \"trabajo\": that name, as they said it. Leave it out to read all their calendars."}
            }}
            """),
        // El periodo con las palabras del usuario: lo resuelve JournalRangeWording, que mira hacia atrás.
        Tool(ReadJournal,
            "Read the user's personal diary: what they wrote about their own days, with an optional mood. Read-only. "
            + "Use it only when they ask what they did, lived or felt, when something happened to them, or about their diary; "
            + "for what they know or have written down as notes use search_notes. Give a range, a query or both.",
            """
            {"type": "object", "additionalProperties": false, "properties": {
              "range": {"type": "string", "description": "The period in the user's own words and nothing else: \"ayer\", \"el viernes\", \"la semana pasada\", \"este mes\", \"noviembre\", \"últimos 10 días\", \"3 de noviembre\". Do not work out dates yourself. Leave it out to look through the whole diary with a query."},
              "query": {"type": "string", "description": "A word, or a few together, that must appear literally in the entry, e.g. \"dentista\". One key word finds more than a phrase."}
            }}
            """),
        // Tareas y plan (asistente-tareas-y-plan design.md D1). Se pagan en cada petición: textos cortos.
        Tool(ListTasks,
            "Read the user's tasks not done yet, overdue ones flagged: what is pending or due. Calendar events are not tasks.",
            """
            {"type": "object", "additionalProperties": false, "properties": {
              "range": {"type": "string", "description": "When they are due, in the user's own words: \"hoy\", \"el viernes\", \"esta semana\". Leave out for everything pending."},
              "area": {"type": "string", "description": "The life area or project they name, as they said it."},
              "query": {"type": "string", "description": "Words of the title."}
            }}
            """),
        Tool(CreateTask,
            "Create a task: something the user has to do. Only when they ask for a task; \"recuérdame\" is set_reminder and \"apunta\" is create_note. It cannot repeat.",
            """
            {"type": "object", "additionalProperties": false, "required": ["title", "area"], "properties": {
              "title": {"type": "string"},
              "area": {"type": "string", "description": "The life area or project the user named. If they named none, ask them instead of calling."},
              "due": {"type": "string", "description": "The day in the user's own words, with the time if they said one: \"el viernes\", \"mañana a las 10\"."},
              "priority": {"type": "string", "enum": ["low", "medium", "high"]},
              "minutes": {"type": "integer", "description": "How long it takes, in multiples of 15."},
              "steps": {"type": "array", "items": {"type": "string"}}
            }}
            """),
        Tool(ProposePlan,
            "Propose when to do the user's tasks today or tomorrow, around their calendar. It reserves nothing.",
            """
            {"type": "object", "additionalProperties": false, "required": ["day"], "properties": {
              "day": {"type": "string", "enum": ["today", "tomorrow"]},
              "area": {"type": "string", "description": "Only if they name a life area."},
              "from": {"type": "string", "description": "HH:mm, only if they say from when."},
              "to": {"type": "string", "description": "HH:mm, only if they say until when."}
            }}
            """),
    ];

    /// <summary>
    /// Solo se envía a quien lo ha permitido: los demás no pagan sus tokens (finanzas-en-asistente
    /// design.md D1 y D4). El periodo lo resuelve JournalRangeWording.
    /// </summary>
    public static readonly AgentTool Finances = Tool(GetFinances,
        "Read the user's money from Kash: this month, budgets, charges, savings and balance forecast, or what they spent in a period.",
        """
        {"type": "object", "additionalProperties": false, "properties": {
          "range": {"type": "string", "description": "For spending: the period in their own words, \"este mes\", \"noviembre\"."},
          "category": {"type": "string", "description": "The spending category or tag they name."},
          "amount": {"type": "number", "description": "Euros of a purchase they are considering."}
        }}
        """);

    private static readonly IReadOnlyList<AgentTool> WithFinances = [.. All, Finances];

    public static IReadOnlyList<AgentTool> For(KashAssistantAccess access)
        => access == KashAssistantAccess.Allowed ? WithFinances : All;

    private static AgentTool Tool(string name, string description, string parameters)
        => new(name, description, JsonDocument.Parse(parameters).RootElement.Clone());
}
